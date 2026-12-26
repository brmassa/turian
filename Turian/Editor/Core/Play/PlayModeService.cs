namespace Turian.Editor.Core;

/// <summary>
/// Runs the game inside the Studio process.
///
/// <para>
/// A session runs on a throwaway deep copy of the scene being edited, so the editor's own hierarchy
/// is never mutated and stopping play needs no restore step. Rendering is left to the Game panel,
/// while the session itself is pumped by <see cref="Tick()"/> from a window-level timer.
/// </para>
/// </summary>
/// <remarks>
/// Not thread-safe: every method is expected to be called from the UI thread, which is also the
/// thread the Game panel ticks on.
/// </remarks>
public sealed partial class PlayModeService(
    IPlaySceneHost sceneTree,
    AssetDatabase assetDatabase,
    IServiceProvider editorServices,
    ILogger logger)
{
    readonly IPlaySceneHost sceneTree = sceneTree;
    readonly AssetDatabase assetDatabase = assetDatabase;
    readonly IServiceProvider editorServices = editorServices;
    readonly ILogger logger = logger;
    readonly IPlayFrameProfiler? frameProfiler = editorServices.GetService<IPlayFrameProfiler>();
    IPlayFrameProfiler? liveFrameProfiler;

    readonly Stopwatch clock = new();
    ServiceProvider? playServices;
    GameLifetimes? lifetimes;
    IServiceProvider? sceneServices;
    SceneTicker? ticker;
    ISceneManager? playSceneManager;
    double lastTickSeconds;

    /// <summary>Gets the current transport state.</summary>
    public PlayState State { get; private set; } = PlayState.Stopped;

    /// <summary>Gets the root of the running copy of the scene, or <c>null</c> when stopped.</summary>
    public Node? PlayRoot { get; private set; }

    /// <summary>Gets the input source bound to the running game.</summary>
    public BufferedInputSource Input { get; } = new();

    /// <summary>
    /// Whether a tick ends the frame of <see cref="Input"/>, for sessions started from now on; see
    /// <see cref="SceneTicker.EndsInputFrame"/>.
    /// </summary>
    public bool EndsInputFrame { get; init; } = true;

    /// <summary>Gets the running game's locale service, if one was configured.</summary>
    public ILocaleContext? Locale => playServices?.GetService<ILocaleContext>();

    /// <summary>The running game's services, live subsystems included, or <c>null</c> outside play mode.</summary>
    public IServiceProvider? Services => sceneServices;

    /// <summary>The running game's lifetimes, or <c>null</c> outside play mode.</summary>
    public GameLifetimes? Lifetimes => lifetimes;

    /// <summary>The current session's hydrated gameplay assets and diagnostics, or null outside Play Mode.</summary>
    public DataAssetSession? DataAssets => lifetimes?.DataAssets;

    /// <summary>
    /// Registers extra services for each session after the project's own, as <see cref="GameRuntime.Start(GamePlayerContext, IInputSource, Action{IServiceCollection})"/>
    /// does for a standalone game; game modules are added after them.
    /// </summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>The running session's fixed tick interval, or the engine default outside play mode, in seconds.</summary>
    public double FixedDeltaTime => ticker?.Clock.FixedDeltaTime ?? SceneTicker.FixedTimestep;

    /// <summary>Raised whenever <see cref="State"/> changes.</summary>
    public event Action<PlayState>? StateChanged;

    /// <summary>Raised before a new play attempt prepares services or runs scene callbacks.</summary>
    public event Action? Starting;

    /// <summary>Gets a value indicating whether a session is running, whether playing or paused.</summary>
    public bool IsActive => State != PlayState.Stopped;

    /// <summary>
    /// Gets the camera the Game panel should render from: the highest-<see cref="CameraComponent.Priority"/>
    /// camera currently in the running hierarchy, or <c>null</c> when the scene has none.
    /// </summary>
    /// <remarks>
    /// Resolved fresh on every access rather than cached — a script (such as a camera-cycling
    /// rig) can reassign <see cref="CameraComponent.Priority"/> mid-session to change which camera
    /// is primary, and caching the first result made every later reassignment silently do nothing.
    /// The walk is one small tree traversal per call; at one call per rendered frame that is not
    /// worth trading away correctness for.
    /// </remarks>
    public ICamera? ActiveCamera => PlayRoot is null ? null : CameraComponent.FindPrimary(PlayRoot);

    // ── Transport ──────────────────────────────────────────────────────────────

    /// <summary>Starts a session on a copy of the currently open scene.</summary>
    /// <returns><c>true</c> if a session started; <c>false</c> when no scene is open or the copy failed.</returns>
    public bool Start() => Start(null);

    /// <summary>
    /// Starts a session on a copy of the currently open scene, optionally overriding the locale the
    /// project's localization settings select. Headless runs use the override to verify
    /// localization without touching the authored settings.
    /// </summary>
    /// <param name="localeOverride">A BCP-47 locale to force for the session, or <c>null</c> to use the project's default.</param>
    /// <returns><c>true</c> if a session started; <c>false</c> when no scene is open or the copy failed.</returns>
    public bool Start(string? localeOverride)
    {
        if (State != PlayState.Stopped)
        {
            return false;
        }

        Starting?.Invoke();
        var editorRoot = sceneTree.CurrentSceneRoot;
        if (editorRoot is null)
        {
            logger.LogWarning("Cannot enter play mode: no scene is open");
            return false;
        }

        if (MissingBrickProblem(editorRoot) is { } problem)
        {
            logger.LogError("Cannot enter play mode: the scene uses components from bricks that are not available. "
                            + "Fix or disable them in the Bricks panel. {Problem}", problem);
            return false;
        }

        Input.Clear();

        ISceneManager sceneManager;
        try { sceneManager = PreparePlayServices(localeOverride); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cannot enter play mode: failed to prepare runtime services");
            AbandonPlayServices();
            return false;
        }
        using var asyncContext = playServices.GetRequiredService<GameLoopScheduler>().EnterContext();

        Node? clone;
        try
        {
            clone = CopyEditedScene(editorRoot);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cannot enter play mode: failed to copy the scene");
            AbandonPlayServices();
            return false;
        }

        if (clone is null)
        {
            logger.LogError("Cannot enter play mode: copying the scene produced no root node");
            AbandonPlayServices();
            return false;
        }

        try
        {
            AdoptCopy(sceneManager, clone);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cannot enter play mode: failed to activate the scene");
            AbandonPlayServices();
            return false;
        }

        PlayRoot = clone;
        ticker = SceneTicker.Compose(playServices, lifetimes!);
        ticker.EndsInputFrame = EndsInputFrame;
        playSceneManager = sceneManager;
        clock.Restart();
        lastTickSeconds = 0d;

        // Point the Scene Tree and Inspector at the running objects, so their values can be watched
        // and tweaked live. Because play runs on a copy, the tweaks vanish when the session ends.
        sceneTree.ShowRuntimeScene(clone);

        SetState(PlayState.Playing);
        logger.LogInformation("Play mode started on a copy of scene {SceneName}", clone.Name);
        return true;
    }

    /// <summary>Freezes the running session. No-op unless currently playing.</summary>
    /// <remarks>
    /// The Studio's pause skips whole frames: while paused, <see cref="Tick()"/> runs no game-loop phase at all and
    /// only pumps cancellations, so the session is inspected exactly as it stopped. That differs on purpose from
    /// pausing the clock in a running game (<see cref="SimulationClock.IsPaused"/>), where every frame phase still
    /// runs with a zero delta and only the fixed ticks stop.
    /// </remarks>
    public void Pause()
    {
        if (State != PlayState.Playing)
        {
            return;
        }

        Input.Clear();
        ticker!.Clock.IsPaused = true;
        SetState(PlayState.Paused);
    }

    /// <summary>Resumes a paused session. No-op unless currently paused.</summary>
    public void Resume()
    {
        if (State != PlayState.Paused)
        {
            return;
        }

        ticker!.Clock.IsPaused = false;
        // Discard the time spent paused, otherwise the first frame back replays it all at once.
        lastTickSeconds = clock.Elapsed.TotalSeconds;
        SetState(PlayState.Playing);
    }

    /// <summary>Advances a paused session by exactly one frame. No-op unless currently paused.</summary>
    public void StepFrame()
    {
        if (State != PlayState.Paused)
        {
            return;
        }

        RunGuarded(() => ticker!.StepFrame());
        FollowActiveScene();
    }

    /// <summary>
    /// Ends the session and discards the running copy. The edited scene is untouched, so this is
    /// all the "revert on exit" that is needed.
    /// </summary>
    public void Stop()
    {
        if (State == PlayState.Stopped)
        {
            return;
        }

        EndLifetimes();
        ticker?.Async.Dispose();
        PlayRoot = null;
        ticker = null;
        playSceneManager = null;
        clock.Reset();
        Input.Clear();

        playServices?.Dispose();
        playServices = null;

        // Back to the edited scene; everything the session changed goes away with the copy.
        sceneTree.ShowEditorScene();

        SetState(PlayState.Stopped);
    }

    // ── Frame ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Advances the session using the session's own clock. Does nothing unless a session is actively
    /// playing, so the caller can pump it unconditionally.
    /// </summary>
    /// <remarks>
    /// The session is pumped by a window-level timer, not by the Game panel: the game must keep
    /// running while that panel is hidden behind another dock tab, closed, or being re-docked.
    /// </remarks>
    public void Tick()
    {
        if (State == PlayState.Paused)
        {
            ticker?.Async.PumpCancellation();
        }

        if (State != PlayState.Playing)
        {
            return;
        }

        var now = clock.Elapsed.TotalSeconds;
        var deltaTime = now - lastTickSeconds;
        lastTickSeconds = now;

        Tick(deltaTime);
    }

    /// <summary>
    /// Advances the session by an explicit <paramref name="deltaTime"/>, in seconds.
    /// Prefer <see cref="Tick()"/>; this overload exists for deterministic tests.
    /// </summary>
    /// <param name="deltaTime">The time elapsed since the previous frame, in seconds.</param>
    public void Tick(double deltaTime)
    {
        if (State == PlayState.Paused)
        {
            ticker?.Async.PumpCancellation();
        }

        if (State != PlayState.Playing)
        {
            return;
        }

        RunGuarded(() => ticker!.Tick(deltaTime));
        FollowActiveScene();
    }

    /// <summary>
    /// Re-points the panels when game code loads a different scene mid-session, so the Scene Tree
    /// keeps showing what is actually running rather than the hierarchy play started with.
    /// </summary>
    void FollowActiveScene()
    {
        if (State == PlayState.Stopped)
        {
            return;
        }

        var activeRoot = playSceneManager?.ActiveScene?.RootNode;
        if (activeRoot is null || ReferenceEquals(activeRoot, PlayRoot))
        {
            return;
        }

        PlayRoot = activeRoot;
        sceneTree.ShowRuntimeScene(activeRoot);
        logger.LogInformation("Play mode followed a scene change to {SceneName}", activeRoot.Name);
    }

    // ── Internals ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Why the project's bricks do not resolve, when the scene also holds components whose types are unavailable;
    /// null when play can go on. A project with unreachable bricks the scene never uses still plays.
    /// </summary>
    string? MissingBrickProblem(Node sceneRoot)
    {
        if (ProjectSettings() is not { ProjectAbsoluteDir.Length: > 0 } settings
            || !sceneRoot.GetComponentsInChildren(typeof(MissingComponent)).Any())
        {
            return null;
        }

        try
        {
            _ = ProjectPackages.Resolve(settings.ProjectAbsoluteDir);
            return null;
        }
        catch (MASS4.Bricks.PackageException ex)
        {
            return ex.Message;
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(playServices))]
    ISceneManager PreparePlayServices(string? localeOverride)
    {
        playServices = BuildPlayServices();
        _ = playServices.GetRequiredService<SimulationClock>();
        playServices.GetRequiredService<ApplicationLifetime>().Start();
        var sceneManager = (SceneManager)playServices.GetRequiredService<ISceneManager>();
        var host = new LifetimeHost(new SubsystemRegistry(playServices.GetServices<SubsystemDescriptor>()), playServices);
        lifetimes = new GameLifetimes(host, sceneManager, ReloadSession);
        lifetimes.Start();
        sceneServices = new SubsystemServiceProvider(playServices, host);
        sceneManager.BindServices(sceneServices);

        if (localeOverride is not null)
        {
            if (playServices.GetService<ILocaleContext>() is { } locale)
            {
                LocaleSelection.TrySetLocale(locale, localeOverride, logger);
            }
            else
            {
                logger.LogWarning("Ignoring locale {Locale}: the project has no localization brick", localeOverride);
            }
        }

        return sceneManager;
    }

    void AddProjectServices(IServiceCollection services)
    {
        var settings = ProjectSettings();
        services.AddSingleton(settings ?? new AppSettings());
        services.AddSingleton<LayerFilter>();
        services.AddSingleton<IPhysicsQueries, PhysicsQueries>();
        services.AddSingleton(new SimulationClock(settings?.Get<TimeSettings>()));
    }

    /// <summary>
    /// Runs one tick, stopping the session if user code throws. A script bug should surface in the
    /// Output panel and drop the Studio back to edit mode, not spam an exception every frame.
    /// </summary>
    void RunGuarded(Action tick)
    {
        try
        {
            using var frame = BeginProfileFrame(PlayFrameSource.Simulation);
            tick();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception in play mode. Stopping play");
            Stop();
        }
    }

    /// <summary>Opens a frame on the active live profiler or the host's configured fallback.</summary>
    public PlayFrameScope BeginProfileFrame(PlayFrameSource source) =>
        (liveFrameProfiler ?? frameProfiler)?.BeginFrame(source) ?? default;

    /// <summary>Sets the live profiler used by Play Mode and the Game Viewport.</summary>
    public void SetLiveFrameProfiler(IPlayFrameProfiler? profiler) => liveFrameProfiler = profiler;

    Node? CopyEditedScene(Node editorRoot) =>
        NodeCloner.DeepClone(editorRoot, awake: false, loader: playServices!.GetRequiredService<IAssetLoader>());

    void AdoptCopy(ISceneManager sceneManager, Node copy)
    {
        sceneManager.AdoptScene(sceneTree.CurrentAsset?.Id ?? Guid.NewGuid(), copy);
        copy.Awake(null, sceneServices ?? throw new InvalidOperationException("Play services are not prepared."));
    }

    // Opens a restarted session on the requested scene, else on a fresh copy of the scene being edited.
    Task ReloadSession(Guid? sceneAssetId)
    {
        if (playSceneManager is not { } sceneManager)
        {
            return Task.CompletedTask;
        }

        if (sceneAssetId is { } requested)
        {
            return sceneManager.LoadSceneAsync(requested);
        }

        if (sceneTree.CurrentSceneRoot is { } editorRoot && CopyEditedScene(editorRoot) is { } copy)
        {
            AdoptCopy(sceneManager, copy);
        }

        return Task.CompletedTask;
    }

    void SetState(PlayState newState)
    {
        if (State == newState)
        {
            return;
        }

        State = newState;
        if (editorServices.GetService(typeof(BuildManager)) is BuildManager buildManager)
        {
            buildManager.SetPlaying(newState != PlayState.Stopped);
        }

        StateChanged?.Invoke(newState);
    }
}
