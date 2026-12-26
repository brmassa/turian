using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using Silk.NET.Input;

namespace Turian.Editor.CLI;

public static partial class Program
{
    static readonly JsonSerializerOptions WorkerJson = new(JsonSerializerDefaults.Web);

    static readonly HashSet<string> ControlKinds =
    [
        "start", "pause", "resume", "step", "stop", "release-all", "input", "text", "sync", "resize", "safe-area",
        "present", "warm", "pose",
    ];

    // The child's pacing target; a loop iteration sleeps only for the time left in this budget.
    static readonly TimeSpan FrameBudget = TimeSpan.FromSeconds(1.0 / 60);

    static Command PlayWorkerCommand(Argument<FileSystemInfo> projectArg)
    {
        var pipeOption = new Option<string>("--pipe") { Required = true };
        var sceneOption = new Option<string>("--scene") { Required = true };
        var sessionOption = new Option<Guid>("--session") { Required = true };
        var generationOption = new Option<long>("--generation") { Required = true };
        var revisionOption = new Option<long>("--revision") { Required = true };
        var command = new Command("playworker", "Run one Studio Play session over a local named pipe")
        {
            projectArg, pipeOption, sceneOption, sessionOption, generationOption, revisionOption,
        };

        command.SetAction((result, cancellationToken) => RunPlayWorker(new WorkerArguments(
            result.GetValue(projectArg)!, result.GetValue(pipeOption)!, result.GetValue(sceneOption)!,
            result.GetValue(sessionOption), result.GetValue(generationOption), result.GetValue(revisionOption)),
            cancellationToken));
        return command;
    }

    static async Task<int> RunPlayWorker(WorkerArguments arguments, CancellationToken cancellationToken)
    {
        // Studio locked the project's packages already; the worker never queries a registry.
        ProjectPackages.Offline = true;
        var (_, pipeName, _, session, generation, revision) = arguments;
        if (session == Guid.Empty || generation < 0 || revision < 0)
        {
            throw new ArgumentException("Invalid Play worker session.");
        }

        var settings = CreateSettings(arguments.Project);
        var profile = BuildProfiles.Active(settings)?.Profile;
        ProjectSettingsLoader.LoadFromSources(settings, profile);
        using var preparation = await PrepareProjectAsync(settings, reimport: true, loadUserCode: true,
            requireUserCode: true, forceImport: false)
            .ConfigureAwait(false);
        using var project = HeadlessProject.Open(settings, Log.Logger, withGraphics: true,
            preparation?.ActiveUserAssembly, profile);
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.ConnectAsync(10_000, cancellationToken).GetAwaiter().GetResult();

        // The prepared worker idles here until Studio sends "start", so Play pays only the scene load and first frame.
        WriteWorkerControl(pipe, new WorkerControl(PlayWorkerProtocol.Version, "hello", session, generation, revision, 0,
            Environment.ProcessId)).GetAwaiter().GetResult();
        var controls = Channel.CreateBounded<WorkerControl>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true,
        });
        using var controlStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var readTask = ReadWorkerControls(pipe, controls.Writer, session, generation, revision, controlStop.Token);
        var startControl = await WaitForWorkerStartAsync(controls.Reader, id => WarmWorkerScene(project, id),
            cancellationToken).ConfigureAwait(false);
        if (startControl is null)
        {
            controlStop.Cancel();
            await readTask.ConfigureAwait(false);
            return 0;
        }

        var connection = new WorkerConnection(pipe, controls, controlStop, readTask);
        await PlayWorkerScene(arguments, project, preparation, connection, startControl, cancellationToken)
            .ConfigureAwait(false);
        return 0;
    }

    // Loads Studio's snapshot, enters Play and runs frames until Studio or the game ends it.
    static async Task PlayWorkerScene(WorkerArguments arguments, HeadlessProject project,
        BuildManager? preparation, WorkerConnection connection, WorkerControl start,
        CancellationToken cancellationToken)
    {
        if (!PlayWorkerProtocol.TryReadDimensions(start.X, start.Y, out var width, out var height))
        {
            throw new ArgumentException("Invalid Play worker frame dimensions.");
        }

        var snapshotJson = File.ReadAllText(arguments.Scene);
        var root = Serializer.LoadData<Node>(snapshotJson, project.Services.GetRequiredService<IAssetLoader>())
            ?? throw new InvalidDataException("The Play worker scene snapshot could not be loaded.");
        var sceneAsset = await LoadWorkerSceneAssetAsync(project, start.ObjectId).ConfigureAwait(false);
        using var editorServices = HeadlessPlay.BuildEditorServices(project, preparation);
        var play = new PlayModeService(new HeadlessPlayHost(root, sceneAsset), project.Database, editorServices,
            Log.Logger);
        if (!play.Start())
        {
            throw new InvalidOperationException("Play mode refused to start.");
        }

        using var outputLock = new SemaphoreSlim(1, 1);
        var output = new WorkerOutput(connection.Pipe, arguments.Session, arguments.Generation, arguments.Revision,
            outputLock, new long[1], cancellationToken);
        var loop = new WorkerLoop(project, play, output, width, height);
        loop.Run(connection, cancellationToken);
    }

    static ISceneCapture CreateWorkerCapture(HeadlessProject project, PlayModeService play, uint width, uint height) =>
        project.Renderer!.CreateCapture(project.Device!, project.Database,
            new SceneCaptureOptions(width, height) { Services = play.Services, Input = play.Input, Playing = true });

    static async Task<Asset?> LoadWorkerSceneAssetAsync(HeadlessProject project, Guid? sceneId)
    {
        if (sceneId is not { } assetId)
        {
            return null;
        }
        return await project.Services.GetRequiredService<IAssetLoader>().LoadAsync<Asset>(assetId)
            .ConfigureAwait(false);
    }

    // Draws the edited scene once, so the assets and pipelines Play needs are already on the GPU. Only the engine's own
    // components take part: project code must first run in the game itself, or its handlers and statics exist twice.
    static void WarmWorkerScene(HeadlessProject project, Guid sceneId)
    {
        try
        {
            var started = Stopwatch.GetTimestamp();
            if (PrefabInstances.ReadPrefabJson(project.Database, sceneId) is not { } json)
            {
                return;
            }
            var expanded = PrefabInstances.Expand(json, id => PrefabInstances.ReadPrefabJson(project.Database, id));
            if (Serializer.LoadData<Node>(expanded, project.Services.GetRequiredService<IAssetLoader>()) is not { } root)
            {
                return;
            }
            KeepEngineComponents(root);
            // Not SceneManager.LoadNodeAsync, which can wait for a scene thread that nothing pumps yet.
            root.Awake(null, project.Services, allowMissingServices: true);
            // No frustum culling: the game's camera may see what this one does not.
            using var capture = project.Renderer!.CreateCapture(project.Device!, project.Database,
                new SceneCaptureOptions(64, 64) { Services = project.Services, FrustumCulling = false });
            capture.Render(root, 0);
            capture.ReadPixels();
            root.DestroyImmediate();
            Log.Logger.LogInformation("Play standby warmed the scene in {Milliseconds:F0} ms",
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Logger.LogDebug(error, "Play standby could not warm the scene");
        }
    }

    static void KeepEngineComponents(Node node)
    {
        foreach (var component in node.Components.Where(static item => item.GetType().Assembly != typeof(Component).Assembly)
                     .ToList())
        {
            _ = node.Components.Remove(component);
        }
        foreach (var child in node.Children)
        {
            KeepEngineComponents(child);
        }
    }

    /// <summary>
    /// Waits for Studio's "start" control, warming the scenes Studio names meanwhile; returns null when Studio stops the
    /// worker or the pipe closes first.
    /// </summary>
    static async Task<WorkerControl?> WaitForWorkerStartAsync(ChannelReader<WorkerControl> controls, Action<Guid> warm,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in controls.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (message.Kind == "start")
                {
                    return message;
                }
                if (message.Kind == "stop")
                {
                    return null;
                }
                if (message is { Kind: "warm", ObjectId: { } sceneId })
                {
                    warm(sceneId);
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException)
        {
            return null;
        }
        return null;
    }

    static async Task ReadWorkerControls(Stream pipe, ChannelWriter<WorkerControl> controls, Guid session,
        long generation, long revision, CancellationToken cancellationToken)
    {
        try
        {
            long previousSequence = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                var bytes = await PlayWorkerProtocol.ReadControlAsync(pipe, cancellationToken).ConfigureAwait(false);
                var message = JsonSerializer.Deserialize<WorkerControl>(bytes, WorkerJson)
                    ?? throw new InvalidDataException("Empty Play worker control message.");
                if (!IsCurrentControl(message, session, generation, revision, previousSequence)
                    || !IsControlKind(message.Kind))
                {
                    throw new InvalidDataException("Invalid Play worker control message.");
                }
                previousSequence = message.Sequence;
                await controls.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            controls.TryComplete();
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidDataException
            or JsonException or ChannelClosedException)
        {
            controls.TryComplete(error);
        }
    }

    static bool IsCurrentControl(WorkerControl message, Guid session, long generation, long revision,
        long previousSequence) =>
        message.Version == PlayWorkerProtocol.Version && message.SessionId == session
        && message.Generation == generation && message.ProjectRevision == revision
        && message.Sequence > previousSequence;

    static bool IsControlKind(string kind) => ControlKinds.Contains(kind);

    static async Task WriteWorkerFrames(Stream pipe, ChannelReader<WorkerFrame> frames, Guid session,
        long generation, long revision, SemaphoreSlim outputLock, long[] outputSequence,
        CancellationToken cancellationToken)
    {
        await foreach (var frame in frames.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await outputLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await PlayWorkerProtocol.WriteFrameAsync(pipe, session, generation, revision,
                    Interlocked.Increment(ref outputSequence[0]),
                    frame.CompletedTimestamp, frame.Image.Width, frame.Image.Height, frame.Image.Pixels,
                    frame.AppliedInputSequence, cancellationToken).ConfigureAwait(false);
            }
            finally { outputLock.Release(); }
        }
    }

    static void WriteWorkerClipboard(Stream pipe, string text, Guid session, long generation, long revision,
        long[] outputSequence, SemaphoreSlim outputLock, CancellationToken cancellationToken)
    {
        if (Encoding.UTF8.GetByteCount(text) > PlayWorkerProtocol.MaximumControlLength)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        outputLock.Wait(timeout.Token);
        try
        {
            PlayWorkerProtocol.WriteClipboardAsync(pipe, session, generation, revision,
                Interlocked.Increment(ref outputSequence[0]), text, timeout.Token).GetAwaiter().GetResult();
        }
        finally { outputLock.Release(); }
    }

    /// <summary>
    /// Renders the frame, then ticks it while playing. Render must come first: the ticker clears input edges at the end
    /// of Tick, and the game UI reads them while rendering.
    /// </summary>
    /// <returns>Whether a frame was rendered.</returns>
    internal static bool AdvanceWorkerFrame(PlayModeService play, bool renderRequested, Action<Node, double> render)
    {
        var playing = play.State == PlayState.Playing;
        var rendered = false;
        if ((playing || renderRequested) && play.PlayRoot is { } root)
        {
            render(root, playing ? 1.0 / 60 : play.FixedDeltaTime);
            rendered = true;
        }
        if (playing)
        {
            HeadlessPlay.TickFrame(play, realtime: true);
        }
        return rendered;
    }

    static void ApplyWorkerInput(BufferedInputSource input, WorkerControl control)
    {
        if (PlayWorkerProtocol.TryApplyTouch(input, control.Button, control.TouchId, control.X, control.Y))
        {
            return;
        }
        if (control.Key is { } key && Enum.TryParse<Key>(key, ignoreCase: true, out var parsedKey))
        {
            if (control.Down == true)
            {
                input.PushKeyDown(parsedKey);
            }
            else if (control.Down == false)
            {
                input.PushKeyUp(parsedKey);
            }
        }
        if (control.Button is { } button && Enum.TryParse<MouseButton>(button, ignoreCase: true, out var parsedButton))
        {
            if (control.Down == true)
            {
                input.PushMouseDown(parsedButton);
            }
            else if (control.Down == false)
            {
                input.PushMouseUp(parsedButton);
            }
        }
        if (control.X is { } x && control.Y is { } y)
        {
            input.PushMouseMove(new Vector2(x, y));
        }
        if (control.Scroll is { } scroll)
        {
            input.PushMouseScroll(scroll);
        }
    }

    static Task WriteWorkerControl(Stream pipe, WorkerControl message) =>
        PlayWorkerProtocol.WriteControlAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(message, WorkerJson));

    sealed record WorkerArguments(FileSystemInfo Project, string Pipe, string Scene, Guid Session, long Generation,
        long Revision);

    sealed record WorkerConnection(Stream Pipe, Channel<WorkerControl> Controls, CancellationTokenSource Stop,
        Task Reading);

    sealed record WorkerOutput(Stream Pipe, Guid Session, long Generation, long Revision, SemaphoreSlim Lock,
        long[] Sequence, CancellationToken Cancellation);

    sealed record WorkerFrame(long Sequence, long CompletedTimestamp, RasterImage Image, long AppliedInputSequence);
    sealed record WorkerControl(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, int ProcessId = 0, string? Key = null, bool? Down = null,
        string? Button = null, float? X = null, float? Y = null, float? Scroll = null, int? ExitCode = null,
        Guid? ObjectId = null, JsonObject? Patch = null, string? JsonValue = null, int? TouchId = null,
        Guid[]? Selected = null);
}
