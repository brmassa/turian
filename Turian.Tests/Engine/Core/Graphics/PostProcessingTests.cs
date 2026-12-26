namespace Turian.Tests;

/// <summary>Pixels of bloom and temporal antialiasing. Skipped without a Vulkan device.</summary>
/// <param name="fixture">Tells whether this machine has a Vulkan device.</param>
[Collection(SerialTests.Name)]
public sealed class PostProcessingTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int middle = ProbeScene.Size / 2;

    /// <summary>A bright plate in front of a black background, on a device with settings of its own.</summary>
    sealed class Stage : IDisposable
    {
        readonly Vulkan vulkan;

        public GraphicsSettings Settings { get; } = new()
        {
            MsaaSamples = 1,
            Bloom = 0f,
            GlobalIllumination = RenderQuality.Off,
            ScreenSpaceReflections = RenderQuality.Off,
            AmbientOcclusion = RenderQuality.Off,
        };

        public ProbeScene Scene { get; }

        public Stage(float brightness)
        {
            var app = new AppSettings();
            app.Loaded.Use(Settings);
            vulkan = new Vulkan(Log.Logger, app);
            Scene = new ProbeScene(vulkan);
            Scene.Add(new EnvironmentComponent { Intensity = 0f });
            Scene.AddBox(Vector3.Zero, new Vector3(1f, 1f, 0.1f), Scene.Glowing(new Vector3(brightness)));
            Scene.Look(new Vector3(0f, 0f, 4f), Vector3.Zero);
        }

        public byte[] Frame(int frames = 1) => [.. Scene.Render(frames)];

        public void Dispose()
        {
            Scene.Dispose();
            vulkan.Device.Dispose();
        }
    }

    Stage Open(float brightness)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        return new Stage(brightness);
    }

    /// <summary>Bloom lights the dark around a bright surface, less with distance, and turning it off undoes it.</summary>
    [Fact]
    public void BloomSpreadsBrightLight()
    {
        using var stage = Open(brightness: 20f);
        var plain = stage.Frame();
        Assert.Equal(0, stage.Scene.At(middle + 24, middle).G);

        stage.Settings.Bloom = 0.3f;
        _ = stage.Frame();
        var near = stage.Scene.At(middle + 24, middle).G;
        var far = stage.Scene.At(middle + 50, middle).G;
        Assert.True(near > far + 10 && near > 20, $"near {near}, far {far}");

        stage.Settings.Bloom = 0f;
        Assert.Equal(plain, stage.Frame());
    }

    /// <summary>The slanted edges get steps in between, and an unchanged view stops changing.</summary>
    [Fact]
    public void TemporalAntialiasingSmoothsEdgesAndSettles()
    {
        using var stage = Open(brightness: 0.4f);
        stage.Scene.Look(new Vector3(1f, 0.7f, 4f), new Vector3(0f, 0.1f, 0f));
        var hard = Between(stage.Frame());
        stage.Settings.TemporalAntialiasing = true;
        var settled = stage.Frame(40);
        var smooth = Between(settled);
        Assert.True(hard == 0 && smooth > 60, $"{hard} pixels between the plate and black without, {smooth} with");

        var next = stage.Frame();
        var change = settled.Zip(next, static (a, b) => Math.Abs(a - b)).Max();
        // A tenth of each frame is new, and it samples other points.
        Assert.True(change <= 24, $"a still view changes by {change}");
        Assert.Equal(settled[(middle * ProbeScene.Size + middle) * 4], next[(middle * ProbeScene.Size + middle) * 4]);

        static int Between(byte[] pixels)
        {
            var plate = pixels[(middle * ProbeScene.Size + middle) * 4 + 1];
            return Enumerable.Range(0, pixels.Length / 4)
                .Count(i => pixels[i * 4 + 1] > 8 && pixels[i * 4 + 1] < plate - 8);
        }
    }

    /// <summary>Nothing of the old view is left after a camera cut or a new size.</summary>
    [Fact]
    public void TemporalAntialiasingKeepsNothingAcrossACut()
    {
        using var stage = Open(brightness: 5f);
        stage.Settings.TemporalAntialiasing = true;
        Assert.True(stage.Frame(10)[(middle * ProbeScene.Size + middle) * 4 + 1] > 150);

        stage.Scene.Look(new Vector3(0f, 0f, 4f), new Vector3(0f, 0f, 8f));
        Assert.All(Colours(stage.Frame()), static value => Assert.Equal(0, value));

        stage.Scene.Look(new Vector3(0f, 0f, 4f), Vector3.Zero);
        _ = stage.Frame(10);
        stage.Scene.Viewer.Resize(64, 64);
        stage.Scene.Viewer.Render(stage.Scene.Root, 0.016);
        var small = new byte[64 * 64 * 4];
        stage.Scene.Viewer.CopyPixels(small);
        Assert.Equal(0, small[1]);
        Assert.True(small[(32 * 64 + 32) * 4 + 1] > 150);

        static IEnumerable<byte> Colours(byte[] pixels) => pixels.Where(static (_, i) => i % 4 != 3);
    }

    /// <summary>What the CPU reads frames back from is cached whenever the device has such memory.</summary>
    [Fact]
    public void ReadbackMemoryIsCached()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var device = fixture.Vulkan.Device;
        const MemoryPropertyFlags cached = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
            | MemoryPropertyFlags.HostCachedBit;
        uint expected;
        try
        {
            expected = device.FindMemoryType(uint.MaxValue, cached);
        }
        catch (VulkanException)
        {
            expected = device.FindMemoryType(uint.MaxValue, cached & ~MemoryPropertyFlags.HostCachedBit);
        }

        Assert.Equal(expected, device.FindReadbackMemoryType(uint.MaxValue));
        Assert.Throws<VulkanException>(() => device.FindReadbackMemoryType(0));
    }
}
