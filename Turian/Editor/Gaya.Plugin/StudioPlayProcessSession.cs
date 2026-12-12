using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using Turian.Editor.Core.Play;
using TouchPhase = Turian.Engine.Core.TouchPhase;

namespace Gaya.Plugin.Turian;

/// <summary>Owns the child process used by Studio Play.</summary>
public sealed partial class StudioPlayProcessSession : IDisposable, IAsyncDisposable
{
    // The first lines name the crash (a FailFast message comes first); the tail holds the frames that follow.
    const int StderrHeadLength = 10;
    const int StderrTailLength = 40;
    static readonly string[] ChildLevelPrefixes = ["crit: ", "fail: ", "warn: ", "info: ", "dbug: ", "trce: "];

    // The child's console format: its logger category, then the event id in brackets, then the message.
    static readonly Regex ChildCategory = new(@"^(?<category>[A-Za-z][\w.]*)\[\d+\] ", RegexOptions.Compiled);

    readonly ILogger logger;
    readonly ILogger studio;
    readonly string? workerPath;
    readonly object gate = new();
    readonly PlayInputLatency latency = new();
    readonly List<string> stderrHead = [];
    readonly Queue<string> stderrTail = new();
    NamedPipeServerStream? pipe;
    PlayProcessSupervisor? process;
    CancellationTokenSource? lifetime;
    Task? reader;
    Task? writerTask;
    Channel<ControlMessage>? controls;
    TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    StudioPlayFrame? latestFrame;
    PlayRuntimeResult? runtimeResult;
    string? runtimeError;
    long lastChildTimestamp;
    long sequence;
    long controlSequence;
    long generation;
    Guid sessionId;
    bool playing;
    bool stopRequested;
    int stopping;
    Exception? transportFailure;
    string? snapshotPath;
    PlayProjectInput? projectInput;

    /// <summary>Creates a process session from the Studio executable path.</summary>
    /// <param name="workerPath">The Studio executable that runs the child process, or null when none is launched.</param>
    /// <param name="logger">Receives the child's output from project code.</param>
    /// <param name="studio">Receives Studio's own diagnostics and the engine's output; null logs them to <paramref name="logger"/>.</param>
    public StudioPlayProcessSession(string? workerPath, ILogger logger, ILogger? studio = null)
    {
        this.workerPath = workerPath;
        this.logger = logger;
        this.studio = studio ?? logger;
    }

    /// <summary>Gets whether a child session is playing; a standby worker that has not been started is not active.</summary>
    public bool IsActive => playing && process is { IsRunning: true };

    /// <summary>Gets whether the child has accepted the session.</summary>
    public bool IsReady { get; private set; }

    /// <summary>Gets the child transport state.</summary>
    public PlayState State { get; private set; } = PlayState.Stopped;

    /// <summary>Gets the current child session identifier.</summary>
    public Guid SessionId => sessionId;

    /// <summary>Gets the latest runtime hierarchy or Inspector command response.</summary>
    public PlayRuntimeResult? RuntimeResult => Volatile.Read(ref runtimeResult);

    /// <summary>Gets the rejection message for the last attempted runtime edit.</summary>
    public string? RuntimeError => Volatile.Read(ref runtimeError);

    /// <summary>Gets the document that launched the current session.</summary>
    public string? PlayingDocumentId { get; private set; }

    /// <summary>Gets the input-to-drawn-frame latency samples of the current session.</summary>
    public PlayInputLatency InputLatency => latency;

    /// <summary>Gets the newest child frame age, or an unbounded age before the first frame.</summary>
    public TimeSpan FrameAge => lastChildTimestamp == 0 ? TimeSpan.MaxValue
        : Stopwatch.GetElapsedTime(Volatile.Read(ref lastChildTimestamp));

    /// <summary>Raised when a new frame or terminal state arrives.</summary>
    public event Action? Changed;

    /// <summary>Raised before the scene snapshot and child process are prepared.</summary>
    public event Action? Starting;

    /// <summary>Gets the most recently received frame, replacing any older unconsumed frame.</summary>
    public StudioPlayFrame? TakeLatestFrame()
    {
        lock (gate)
        {
            var current = latestFrame;
            latestFrame = null;
            return current;
        }
    }

    /// <summary>Sends a pause or resume command to the child.</summary>
    public async Task SetPausedAsync(bool paused)
    {
        await SendAsync(paused ? "pause" : "resume").ConfigureAwait(false);
        State = paused ? PlayState.Paused : PlayState.Playing;
        Changed?.Invoke();
    }

    /// <summary>Advances one paused child frame.</summary>
    public Task StepAsync() => SendAsync("step");

    /// <summary>Requests an updated hierarchy from the child.</summary>
    public Task RequestRuntimeSnapshotAsync() => SendAsync("runtime-snapshot");

    /// <summary>Edits a child value only if it still matches the observed scene revision.</summary>
    public Task EditRuntimeAsync(long revision, Guid nodeId, Guid? componentId, string member, string jsonValue)
    {
        Volatile.Write(ref runtimeError, null);
        return SendAsync("runtime-edit", expectedSceneRevision: revision, objectId: nodeId, componentId: componentId,
            member: member, jsonValue: jsonValue);
    }

    /// <summary>Stops the child and releases all forwarded input; an in-flight launch is aborted rather than awaited.</summary>
    public Task StopAsync()
    {
        launchCancel?.Cancel();
        return StopAsync(userRequested: true);
    }

    async Task StopAsync(bool userRequested)
    {
        await playGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync(userRequested).ConfigureAwait(false);
        }
        finally
        {
            playGate.Release();
        }
    }

    // Callers that already hold playGate call this directly, since the gate is not reentrant.
    async Task StopCoreAsync(bool userRequested)
    {
        var current = process;
        if (Interlocked.Exchange(ref stopping, 1) != 0)
        {
            return;
        }
        if (current is null)
        {
            await DisposePipeAsync().ConfigureAwait(false);
            lifetime?.Dispose();
            lifetime = null;
            DeleteSnapshot();
            return;
        }
        stopRequested = userRequested;
        if (userRequested)
        {
            current.MarkStopRequested();
        }
        try
        {
            await SendAsync("stop").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            studio.LogDebug(ex, "Play child stop message could not be sent");
        }
        controls?.Writer.TryComplete();
        if (writerTask is not null)
        {
            try { await writerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
            {
                studio.LogDebug(ex, "Play worker control writer did not drain before stop");
            }
        }
        process = null;
        try
        {
            await current.Completion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        lifetime?.Cancel();
        if (reader is not null)
        {
            try
            {
                await reader.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        await DisposePipeAsync().ConfigureAwait(false);
        await current.DisposeAsync().ConfigureAwait(false);
        lifetime?.Dispose();
        lifetime = null;
        controls = null;
        writerTask = null;
        IsReady = false;
        playing = false;
        State = PlayState.Stopped;
        PlayingDocumentId = null;
        DeleteSnapshot();
        Changed?.Invoke();
    }

    async ValueTask DisposePipeAsync()
    {
        if (pipe is not null)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
        pipe = null;
        lifetime?.Dispose();
        lifetime = null;
    }

    void DeleteSnapshot()
    {
        if (Interlocked.Exchange(ref snapshotPath, null) is { } path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                studio.LogWarning(ex, "Could not delete Play scene snapshot {Path}", path);
            }
        }
        try
        {
            Interlocked.Exchange(ref projectInput, null)?.Dispose();
        }
        catch (IOException ex)
        {
            studio.LogWarning(ex, "Could not delete Play project input snapshot");
        }
    }

    /// <summary>Releases all keys and buttons in the child.</summary>
    public Task ReleaseAllAsync() => SendAsync("release-all");

    /// <summary>Sends one normalized keyboard or pointer event.</summary>
    public Task SendInputAsync(string? key = null, bool? down = null, string? button = null,
        float? x = null, float? y = null, float? scroll = null) =>
        SendAsync("input", key, down, button, x, y, scroll);

    /// <summary>Sends one finger event at a render-pixel position; the phase is Began, Moved or Ended.</summary>
    public Task SendTouchAsync(TouchPhase phase, int id, Vector2 position) =>
        PlayWorkerProtocol.FormatTouchButton(phase) is { } button
            ? SendAsync("input", button: button, x: position.X, y: position.Y, touchId: id)
            : Task.CompletedTask;

    /// <summary>Asks the child to render at a new pixel size; the worker ignores sizes it cannot capture.</summary>
    public Task ResizeAsync(uint width, uint height) => SendAsync("resize", x: width, y: height);

    /// <summary>
    /// Asks the child to scale each frame to this size on the GPU before sending it; the game still renders and lays out
    /// at the full size. Sizes above the render size clamp to it, and invalid sizes are ignored.
    /// </summary>
    public Task PresentSizeAsync(uint width, uint height) => SendAsync("present", x: width, y: height);

    /// <summary>Tells the child the safe-area insets of the previewed device so the game reads them from its service.</summary>
    public Task SafeAreaAsync(SafeAreaInsets insets) =>
        SendAsync("safe-area", jsonValue: PlayWorkerProtocol.FormatSafeArea(insets));

    Task SendAsync(string kind, string? key = null, bool? down = null, string? button = null,
        float? x = null, float? y = null, float? scroll = null, long? expectedSceneRevision = null,
        Guid? objectId = null, Guid? componentId = null, string? member = null, string? jsonValue = null,
        int? touchId = null)
    {
        // A standby worker has no active session yet, but it must still take the start and stop controls.
        var deliverable = kind is "start" or "stop" ? process is { IsRunning: true } : IsActive;
        if (controls is not { } channel || !deliverable)
        {
            return Task.CompletedTask;
        }
        lock (gate)
        {
            var message = new ControlMessage(PlayWorkerProtocol.Version, kind, sessionId, generation, 1,
                ++controlSequence, key, down, button, x, y, scroll, expectedSceneRevision, objectId, componentId,
                member, jsonValue, touchId);
            if (channel.Writer.TryWrite(message))
            {
                if (kind == "input")
                {
                    latency.Sent(message.Sequence, Stopwatch.GetTimestamp());
                }
                return Task.CompletedTask;
            }
        }
        if (kind != "stop")
        {
            transportFailure = new IOException("Play worker control queue is full.");
            _ = StopIfGenerationAsync(generation);
        }
        return Task.CompletedTask;
    }

    static async Task WriteControlsAsync(Stream target, ChannelReader<ControlMessage> reader,
        CancellationToken cancellationToken)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        await foreach (var message in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(message, json);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await PlayWorkerProtocol.WriteControlAsync(target, body, timeout.Token).ConfigureAwait(false);
        }
    }

    async Task ReadAsync(Stream source, CancellationToken cancellationToken)
    {
        var worker = generation;
        try
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var helloBytes = await PlayWorkerProtocol.ReadControlAsync(source, cancellationToken).ConfigureAwait(false);
            var hello = JsonSerializer.Deserialize<WorkerControl>(helloBytes, json)
                ?? throw new InvalidDataException("Play worker sent an empty handshake.");
            if (hello.Version != PlayWorkerProtocol.Version || hello.Kind != "hello" || hello.SessionId != sessionId
                || hello.Generation != generation || hello.ProjectRevision != 1 || hello.Sequence != 0)
            {
                throw new InvalidDataException("Play worker handshake does not match the active session.");
            }
            IsReady = true;
            Changed?.Invoke();
            ready.TrySetResult();
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await PlayWorkerProtocol.ReadServerMessageAsync(source, sessionId, generation, 1, sequence,
                    cancellationToken).ConfigureAwait(false);
                sequence = message.Sequence;
                if (message.RuntimeJson is { } runtimeJson)
                {
                    var result = JsonSerializer.Deserialize<PlayRuntimeResult>(runtimeJson, json)
                        ?? throw new InvalidDataException("The Play worker sent an empty runtime snapshot.");
                    Volatile.Write(ref runtimeResult, result);
                    if (!result.Accepted)
                    {
                        Volatile.Write(ref runtimeError, result.Error ?? "The runtime edit was rejected.");
                    }
                    Changed?.Invoke();
                    continue;
                }
                var next = message.Frame ?? throw new InvalidDataException("The Play worker sent an empty frame.");
                lock (gate)
                {
                    latestFrame = new StudioPlayFrame(next.Bgra, (uint)next.Width, (uint)next.Height,
                        next.CompletedTimestamp, Stopwatch.GetTimestamp(), next.AppliedInputSequence);
                }
                Volatile.Write(ref lastChildTimestamp, next.CompletedTimestamp);
                firstFrame.TrySetResult();
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            ready.TrySetException(ex);
            IsReady = false;
            State = PlayState.Stopped;
            if (!stopRequested)
            {
                transportFailure = ex;
                _ = StopIfGenerationAsync(worker);
            }
            Changed?.Invoke();
        }
    }

    ValueTask OnOutput(PlayProcessOutput output)
    {
        if (output.Stream == PlayProcessStream.StandardError)
        {
            lock (gate)
            {
                if (stderrHead.Count < StderrHeadLength)
                {
                    stderrHead.Add(output.Line);
                }
                else
                {
                    stderrTail.Enqueue(output.Line);
                    if (stderrTail.Count > StderrTailLength)
                    {
                        stderrTail.Dequeue();
                    }
                }
            }
        }
        // Output from a standby worker is only diagnostic: its startup text must not read as a Play log.
        var text = ChildMessage(output.Line);
        var target = IsEngineLine(text) ? studio : logger;
        target.Log(playing ? ChildLogLevel(output) : LogLevel.Debug, "{Line}", text);
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes the child logger's level prefix, since the mapped level already carries it.</summary>
    internal static string ChildMessage(string line)
    {
        var prefix = ChildLevelPrefixes.FirstOrDefault(candidate =>
            line.StartsWith(candidate, StringComparison.Ordinal));
        return prefix is null ? line : line[prefix.Length..];
    }

    /// <summary>
    /// Whether a child line names an engine category, such as <c>Turian[0]</c>: that is Studio output, not project output.
    /// </summary>
    internal static bool IsEngineLine(string text)
    {
        var match = ChildCategory.Match(text);
        return match.Success && LogOrigin.IsInternal(match.Groups["category"].Value);
    }

    /// <summary>Maps the console level prefix the child's logger writes to a log level, else falls back to its stream.</summary>
    internal static LogLevel ChildLogLevel(PlayProcessOutput output)
    {
        var line = output.Line;
        return line switch
        {
            _ when line.StartsWith("crit:", StringComparison.Ordinal) => LogLevel.Critical,
            _ when line.StartsWith("fail:", StringComparison.Ordinal) => LogLevel.Error,
            _ when line.StartsWith("warn:", StringComparison.Ordinal) => LogLevel.Warning,
            _ when line.StartsWith("info:", StringComparison.Ordinal) => LogLevel.Information,
            _ when line.StartsWith("dbug:", StringComparison.Ordinal) => LogLevel.Debug,
            _ when line.StartsWith("trce:", StringComparison.Ordinal) => LogLevel.Trace,
            _ => output.Stream == PlayProcessStream.StandardError ? LogLevel.Error : LogLevel.Information,
        };
    }

    void OnExit(PlayProcessExit exit)
    {
        DeleteSnapshot();
        var wasPlaying = playing;
        playing = false;
        if (!stopRequested)
        {
            string tail;
            lock (gate)
            {
                tail = string.Join(Environment.NewLine, stderrHead.Concat(stderrTail));
            }
            if (wasPlaying)
            {
                studio.LogError(transportFailure, "Play child exited unexpectedly (PID {ProcessId}, exit code {ExitCode}, "
                    + "session {SessionId}, generation {Generation}, revision {ProjectRevision})\n{StderrTail}",
                    exit.ProcessId, exit.ExitCode, sessionId, generation, 1, tail);
            }
            else
            {
                studio.LogWarning("Play standby worker exited unexpectedly (PID {ProcessId}, exit code {ExitCode})\n{StderrTail}",
                    exit.ProcessId, exit.ExitCode, tail);
            }
        }
        IsReady = false;
        if (!wasPlaying)
        {
            return;
        }
        if (latency.Count > 0)
        {
            studio.LogInformation("Play input latency p95 {Milliseconds} over {Samples} samples",
                Math.Round(latency.P95Milliseconds(), 1), latency.Count);
        }
        State = PlayState.Stopped;
        PlayingDocumentId = null;
        lock (gate)
        {
            latestFrame = null;
        }
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        DisposeStandby();
        await StopAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        DisposeStandby();
        StopAsync().GetAwaiter().GetResult();
    }

    sealed record WorkerControl(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, int ProcessId = 0);
    sealed record ControlMessage(int Version, string Kind, Guid SessionId, long Generation,
        long ProjectRevision, long Sequence, string? Key, bool? Down, string? Button, float? X, float? Y,
        float? Scroll, long? ExpectedSceneRevision, Guid? ObjectId, Guid? ComponentId, string? Member,
        string? JsonValue, int? TouchId = null);
}

/// <summary>One validated child frame and its monotonic timing metadata.</summary>
/// <param name="Pixels">The raw premultiplied BGRA pixels.</param>
/// <param name="Width">The frame width.</param>
/// <param name="Height">The frame height.</param>
/// <param name="ChildTimestamp">The child's monotonic completion timestamp.</param>
/// <param name="ReceivedTimestamp">The monotonic timestamp at which Studio received the frame.</param>
/// <param name="AppliedInputSequence">The last input control sequence the child had applied before rendering the frame.</param>
public sealed record StudioPlayFrame(byte[] Pixels, uint Width, uint Height, long ChildTimestamp, long ReceivedTimestamp,
    long AppliedInputSequence);
