namespace Turian.Tests;

/// <summary>Release gate: the safe area the Game panel sends reaches the worker's SafeAreaService.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlaySafeAreaTests(VulkanFixture vulkan) : IClassFixture<VulkanFixture>
{
    const string ProbeSource = """
        using System.Text.Json.Serialization;
        namespace Usercode;
        public sealed class SafeAreaProbe : Component
        {
            [InjectService, JsonIgnore]
            public SafeAreaService? SafeArea { get; private set; }

            public int Left { get; private set; }
            public int Top { get; private set; }
            public int Right { get; private set; }
            public int Bottom { get; private set; }

            public override void OnUpdate(float deltaTime)
            {
                if (SafeArea is null)
                {
                    return;
                }

                var insets = SafeArea.Insets;
                Left = insets.Left;
                Top = insets.Top;
                Right = insets.Right;
                Bottom = insets.Bottom;
            }
        }
        """;

    /// <summary>Insets sent with SafeAreaAsync are read back from the worker's service through a runtime snapshot.</summary>
    [Fact]
    public async Task SafeAreaSentToTheWorkerReachesItsService()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-safe-area-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var probe = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "SafeAreaProbe.cs", probe, ProbeSource);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            await StudioPlayE2E.StartAsync(session, project, StudioPlayE2E.SceneJson("Safe area", probe), token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            await session.SafeAreaAsync(new SafeAreaInsets(3, 5, 7, 9));

            while (ReadInsets(session) != (3, 5, 7, 9))
            {
                await session.RequestRuntimeSnapshotAsync();
                await Task.Delay(100, token);
            }

            Assert.Equal((3, 5, 7, 9), ReadInsets(session));

            // The same worker also scales frames on the GPU: a present size below the 64x64 render size shrinks them.
            await session.PresentSizeAsync(32, 16);
            StudioPlayFrame frame;
            do
            {
                frame = await StudioPlayE2E.WaitForFrameAsync(session, token);
            }
            while (frame.Width != 32 || frame.Height != 16);

            Assert.Equal(32 * 16 * 4, frame.Pixels.Length);
            await session.StopAsync();
        }
        finally
        {
            LogBuffer.Clear();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    static (int, int, int, int) ReadInsets(StudioPlayProcessSession session)
    {
        var properties = session.RuntimeResult?.Snapshot.Root.Components
            .FirstOrDefault(static component => component.Type.EndsWith("SafeAreaProbe", StringComparison.Ordinal))
            ?.Properties;
        int Value(string name) => properties?.FirstOrDefault(property => property.Name == name) is { } property
            ? int.Parse(property.JsonValue, CultureInfo.InvariantCulture)
            : -1;
        return (Value("Left"), Value("Top"), Value("Right"), Value("Bottom"));
    }
}
