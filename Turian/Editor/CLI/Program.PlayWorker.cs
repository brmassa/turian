using System.IO.Pipes;
using System.Threading;
using System.Threading.Channels;
using Silk.NET.Input;

namespace Turian.Editor.CLI;

public static partial class Program
{
    static readonly JsonSerializerOptions WorkerJson = new(JsonSerializerDefaults.Web);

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

        command.SetAction(async (result, cancellationToken) =>
        {
            // Studio locked the project's packages already; the worker never queries a registry.
            ProjectPackages.Offline = true;
            if (result.GetValue(sessionOption) == Guid.Empty || result.GetValue(generationOption) < 0 ||
                result.GetValue(revisionOption) < 0)
            {
                throw new ArgumentException("Invalid Play worker session.");
            }

            var settings = CreateSettings(result.GetValue(projectArg)!);
            var profile = BuildProfiles.Active(settings)?.Profile;
            ProjectSettingsLoader.LoadFromSources(settings, profile);
            using var preparation = await PrepareProjectAsync(settings, reimport: true, loadUserCode: true,
                requireUserCode: true, forceImport: false)
                .ConfigureAwait(false);
            using var project = HeadlessProject.Open(settings, Log.Logger, withGraphics: true,
                preparation?.ActiveUserAssembly, profile);
            using var pipe = new NamedPipeClientStream(".", result.GetValue(pipeOption)!, PipeDirection.InOut,
                PipeOptions.Asynchronous);
            pipe.ConnectAsync(10_000, cancellationToken).GetAwaiter().GetResult();

            // The prepared worker idles here until Studio sends "start", so Play pays only the scene load and first frame.
            var session = result.GetValue(sessionOption);
            var generation = result.GetValue(generationOption);
            var revision = result.GetValue(revisionOption);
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
            var startControl = await WaitForWorkerStartAsync(controls.Reader, cancellationToken).ConfigureAwait(false);
            if (startControl is null)
            {
                controlStop.Cancel();
                await readTask.ConfigureAwait(false);
                return 0;
            }
            if (!PlayWorkerProtocol.TryReadDimensions(startControl.X, startControl.Y, out var width, out var height))
            {
                throw new ArgumentException("Invalid Play worker frame dimensions.");
            }

            var snapshotJson = File.ReadAllText(result.GetValue(sceneOption)!);
            var root = Serializer.LoadData<Node>(snapshotJson, project.Services.GetRequiredService<IAssetLoader>())
                ?? throw new InvalidDataException("The Play worker scene snapshot could not be loaded.");
            var sceneAsset = await LoadWorkerSceneAssetAsync(project, startControl.ObjectId).ConfigureAwait(false);
            using var editorServices = HeadlessPlay.BuildEditorServices(project, preparation);
            var play = new PlayModeService(new HeadlessPlayHost(root, sceneAsset), project.Database, editorServices,
                Log.Logger);
            if (!play.Start())
            {
                throw new InvalidOperationException("Play mode refused to start.");
            }

            var capture = CreateWorkerCapture(project, play, width, height);
            var safeArea = play.Services?.GetService<SafeAreaService>();
            safeArea?.SetScreen(new Int2((int)width, (int)height));
            var frames = Channel.CreateBounded<WorkerFrame>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true,
            });
            using var outputLock = new SemaphoreSlim(1, 1);
            var outputSequence = new long[1];
            var writeTask = WriteWorkerFrames(pipe, frames.Reader, session, generation, revision, outputLock,
                outputSequence, cancellationToken);
            long frameSequence = 0;
            long appliedInputSequence = 0;
            long sceneRevision = 0;
            Node? trackedRoot = null;
            var trackedStructure = 0;
            var renderOnce = false;
            uint presentWidth = 0;
            uint presentHeight = 0;
            var stop = false;
            try
            {
                while (!stop && play.IsActive && !cancellationToken.IsCancellationRequested)
                {
                    var frameStart = Stopwatch.GetTimestamp();
                    if (writeTask.IsFaulted)
                    {
                        throw new IOException("Play worker frame pipe failed.", writeTask.Exception);
                    }
                    // The ticker clears input edges itself while playing, so only a paused session needs a manual clear.
                    if (play.State != PlayState.Playing)
                    {
                        play.Input.NewFrame();
                    }
                    if (play.PlayRoot is { } structureRoot)
                    {
                        var structure = PlayRuntimeState.StructureSignature(structureRoot);
                        if (!ReferenceEquals(structureRoot, trackedRoot) || structure != trackedStructure)
                        {
                            trackedRoot = structureRoot;
                            trackedStructure = structure;
                            sceneRevision = checked(sceneRevision + 1);
                        }
                    }
                    var stepped = false;
                    while (controls.Reader.TryRead(out var control))
                    {
                        switch (control.Kind)
                        {
                            case "pause": play.Input.Clear(); play.Pause(); break;
                            case "resize":
                                if (PlayWorkerProtocol.TryReadDimensions(control.X, control.Y, out var resizedWidth,
                                        out var resizedHeight) && (resizedWidth != width || resizedHeight != height))
                                {
                                    capture.Dispose();
                                    width = resizedWidth;
                                    height = resizedHeight;
                                    capture = CreateWorkerCapture(project, play, width, height);
                                    capture.SetOutputSize(presentWidth, presentHeight);
                                    renderOnce = true;
                                    safeArea?.SetScreen(new Int2((int)width, (int)height));
                                }
                                break;
                            case "present":
                                if (PlayWorkerProtocol.TryReadDimensions(control.X, control.Y, out var newPresentWidth,
                                        out var newPresentHeight))
                                {
                                    (presentWidth, presentHeight) = (newPresentWidth, newPresentHeight);
                                    capture.SetOutputSize(presentWidth, presentHeight);
                                    renderOnce = true;
                                }
                                break;
                            case "safe-area":
                                if (PlayWorkerProtocol.TryReadSafeArea(control.JsonValue, out var insets))
                                {
                                    safeArea?.SetInsets(insets);
                                }
                                break;
                            case "resume": play.Resume(); break;
                            case "step":
                                if (play.State == PlayState.Paused)
                                {
                                    play.StepFrame();
                                    stepped = true;
                                }
                                break;
                            case "stop":
                            case "release-all": play.Input.Clear(); stop = control.Kind == "stop"; break;
                            case "input":
                                ApplyWorkerInput(play.Input, control);
                                appliedInputSequence = control.Sequence;
                                break;
                            case "runtime-snapshot":
                                try
                                {
                                    var snapshot = PlayRuntimeState.Capture(play.PlayRoot!, sceneRevision);
                                    WriteWorkerRuntime(pipe, new PlayRuntimeResult(true, null, snapshot), session,
                                        generation, revision, outputSequence, outputLock, cancellationToken);
                                }
                                catch (Exception error) when (error is not OperationCanceledException)
                                {
                                    Log.Logger.LogWarning(error, "Runtime Inspector snapshot failed; game continues.");
                                }
                                break;
                            case "runtime-edit":
                                try
                                {
                                    var command = new PlayRuntimeCommand(session, generation, revision,
                                        control.ExpectedSceneRevision ?? -1, control.Sequence,
                                        control.ObjectId ?? Guid.Empty, control.ComponentId, control.Member ?? "",
                                        control.JsonValue ?? "");
                                    var editResult = PlayRuntimeState.Apply(play.PlayRoot!, sceneRevision, command,
                                        out sceneRevision);
                                    renderOnce |= editResult.Accepted;
                                    WriteWorkerRuntime(pipe, editResult, session, generation, revision, outputSequence,
                                        outputLock, cancellationToken);
                                }
                                catch (Exception error) when (error is not OperationCanceledException)
                                {
                                    Log.Logger.LogWarning(error, "Runtime Inspector edit failed; game continues.");
                                }
                                break;
                        }
                    }

                    if (AdvanceWorkerFrame(play, stepped || renderOnce, (root, delta) =>
                    {
                        capture.Render(root, delta, play.ActiveCamera);
                        var image = capture.ReadPixels();
                        frames.Writer.TryWrite(new WorkerFrame(++frameSequence, Stopwatch.GetTimestamp(), image,
                            appliedInputSequence));
                    }))
                    {
                        renderOnce = false;
                    }

                    if (controls.Reader.Completion.IsCompleted)
                    {
                        stop = true;
                    }
                    var remaining = FrameBudget - Stopwatch.GetElapsedTime(frameStart);
                    if (remaining > TimeSpan.Zero)
                    {
                        Thread.Sleep(remaining);
                    }
                }
            }
            finally
            {
                play.Input.Clear();
                play.Stop();
                controlStop.Cancel();
                controls.Writer.TryComplete();
                frames.Writer.TryComplete();
                capture.Dispose();
            }

            if (controls.Reader.Completion.Exception is { } controlError)
            {
                throw new IOException("Play worker control pipe failed.", controlError);
            }
            readTask.GetAwaiter().GetResult();
            writeTask.GetAwaiter().GetResult();
            return 0;
        });
        return command;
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

    /// <summary>Waits for Studio's "start" control; returns null when Studio stops the worker or the pipe closes first.</summary>
    static async Task<WorkerControl?> WaitForWorkerStartAsync(ChannelReader<WorkerControl> controls,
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
                if (message.Version != PlayWorkerProtocol.Version || message.SessionId != session ||
                    message.Generation != generation || message.ProjectRevision != revision ||
                    message.Sequence <= previousSequence || message.Kind is not ("start" or "pause" or "resume" or "step"
                        or "stop" or "release-all" or "input" or "runtime-snapshot" or "runtime-edit" or "resize"
                        or "safe-area" or "present"))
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

    static void WriteWorkerRuntime(Stream pipe, object response, Guid session, long generation, long revision,
        long[] outputSequence, SemaphoreSlim outputLock, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(response, WorkerJson);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        outputLock.Wait(timeout.Token);
        try
        {
            PlayWorkerProtocol.WriteRuntimeAsync(pipe, session, generation, revision,
                Interlocked.Increment(ref outputSequence[0]), payload,
                timeout.Token).GetAwaiter().GetResult();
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

    sealed record WorkerFrame(long Sequence, long CompletedTimestamp, RasterImage Image, long AppliedInputSequence);
    sealed record WorkerControl(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, int ProcessId = 0, string? Key = null, bool? Down = null,
        string? Button = null, float? X = null, float? Y = null, float? Scroll = null, int? ExitCode = null,
        long? ExpectedSceneRevision = null, Guid? ObjectId = null, Guid? ComponentId = null,
        string? Member = null, string? JsonValue = null, int? TouchId = null);
}
