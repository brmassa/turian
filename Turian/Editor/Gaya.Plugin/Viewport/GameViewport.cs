namespace Gaya.Plugin.Turian;

/// <summary>
/// Renders what the scene's primary camera sees, as a live, non-interactive preview of the
/// edited scene while nothing is playing, and the running session — fully interactive — once Play
/// starts. The Guinevere counterpart of StudioA's <c>GameViewControl</c>.
///
/// <para>
/// <see cref="ResolveSource"/> is the one place the two modes differ. Preview needs no session: it
/// reads the same live hierarchy the Scene View does, so moving or lighting objects there shows up
/// here on the next frame with no scripts running. Input is forwarded only while a session is
/// playing, so the preview is never interactive.
/// </para>
///
/// <para>
/// This viewport only <em>displays</em> a session; the session itself is pumped by
/// <see cref="GayaPlugin.Tick"/> at window level, so hiding the panel behind another dock tab
/// does not freeze the game.
/// </para>
/// </summary>
sealed partial class GameViewport : IDisposable
{
    readonly Vulkan vulkan;
    readonly AssetDatabase assets;
    readonly SceneTreeController sceneTree;
    readonly PlayModeService playMode;
    readonly StudioPlayProcessSession? processPlay;
    readonly ILogger log;
    readonly SceneViewSettings viewSettings;
    readonly IPlayFrameProfiler? frameProfiler;
    readonly FrameStatistics panelStatistics = new();

    bool showStatistics;
    bool statisticsVisible;
    GameStatisticsDrawing? statisticsDrawing;

    readonly GameKeyboardInput? keyboard;
    readonly HashSet<MouseButton> heldButtons = [];
    readonly ViewportPickerCatalog? pickers;
    readonly ViewportGesture pickGesture = new();
    Vector2 pickPress;
    bool pickAdditive;
    bool pickToggle;

    SceneViewerService? service;
    IUiPresenter? uiPresenter;
    IServiceProvider? uiServices;
    Node? overlayRoot;
    IRenderStatisticsTarget? statisticsTarget;
    CameraComponent? lastResizedCamera;
    string? failure;
    readonly StudioLocalization text;
    bool renderFailed;

    byte[] pixels = [];
    SKImage? frame;

    /// <summary>Creates the viewport over the shared device and the editor's play session.</summary>
    /// <param name="vulkan">Shared device the offscreen target is allocated from.</param>
    /// <param name="assets">The asset database materials and textures are read from.</param>
    /// <param name="sceneTree">Supplies the edited hierarchy the stopped panel previews.</param>
    /// <param name="playMode">The session to display and forward input to.</param>
    /// <param name="log">Where an unusable device is reported.</param>
    /// <param name="cameraSettings">Shared environment preferences used by both Studio viewports.</param>
    /// <param name="frameProfiler">Optional collector for CPU-side viewport work during Play.</param>
    /// <param name="keyboard">The keyboard route shared with the Studio play commands.</param>
    /// <param name="pickers">Lets editor bricks handle a click while nothing plays; null means none.</param>
    /// <param name="processPlay">Optional opt-in child process that supplies frames and receives input.</param>
    /// <param name="localization">Translates the viewport's messages; null means English.</param>
    /// <param name="gameView">The resolution and device preset to show; null means the free panel size.</param>
    public GameViewport(
        Vulkan vulkan, AssetDatabase assets, SceneTreeController sceneTree, PlayModeService playMode, ILogger log,
        EditorCameraSettings? cameraSettings = null, IPlayFrameProfiler? frameProfiler = null,
        GameKeyboardInput? keyboard = null, ViewportPickerCatalog? pickers = null,
        StudioPlayProcessSession? processPlay = null, StudioLocalization? localization = null,
        GameViewSettings? gameView = null)
    {
        this.gameView = gameView;
        text = localization ?? new StudioLocalization();
        this.pickers = pickers;
        this.vulkan = vulkan;
        this.assets = assets;
        this.sceneTree = sceneTree;
        this.playMode = playMode;
        this.processPlay = processPlay;
        this.frameProfiler = frameProfiler;
        this.log = log;
        this.keyboard = keyboard;
        viewSettings = cameraSettings?.View ?? new SceneViewSettings();

        playMode.StateChanged += OnPlayStateChanged;
    }

    /// <summary>Whether the Game panel displays its own statistics overlay during Play.</summary>
    public bool ShowStatistics
    {
        get => showStatistics;
        set
        {
            if (showStatistics == value)
            {
                return;
            }

            showStatistics = value;
            panelStatistics.Clear();
        }
    }

    /// <summary>Builds the panel overlay and draws the camera after layout resolves the viewport rectangle.</summary>
    /// <param name="gui">The GUI for this frame.</param>
    public void Render(Gui gui)
    {
        if (playMode.State == PlayState.Playing)
        {
            gui.RequestFrame();
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            statisticsVisible = ShowStatistics && playMode.State == PlayState.Playing;
        }

        if (gui.Pass == Pass.Pass2Render)
        {
            if (processPlay?.IsActive == true)
            {
                gui.RequestFrame();
                if (processPlay.IsReady && processPlay.State == PlayState.Playing
                    && processPlay.FrameAge < TimeSpan.FromMilliseconds(500))
                {
                    keyboard?.Render(gui, new ProcessPlayInputSink(processPlay));
                }
            }
            else if (playMode.State == PlayState.Playing && failure is null)
            {
                keyboard?.Render(gui, playMode.Input);
            }

            RenderViewport(gui);
        }

        RenderStatisticsOverlay(gui);
    }

    void RenderStatisticsOverlay(Gui gui)
    {
        if (!statisticsVisible)
        {
            return;
        }

        using (gui.Node(-1, -1, "game/statistics").Expand().Absolute(0, 0).HitTestVisible(false).Enter())
        {
            gui.SetZIndex(1);
            if (gui.Pass != Pass.Pass2Render || !ShowStatistics || panelStatistics.Count == 0)
            {
                return;
            }

            statisticsDrawing ??= new GameStatisticsDrawing(panelStatistics, sceneTree);
            gui.CurrentNode.DrawList.Add(statisticsDrawing);
        }
    }

    void RenderViewport(Gui gui)
    {
        try
        {
            RenderViewportFrame(gui);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The game viewport failed to render");
            ReleaseInput();
            renderFailed = true;
            failure = L("Game rendering failed — see the log.");
            gui.DrawText(text.T(failure), ThemeTokens.Current.Text(12), ThemeTokens.Current.Error, centerInRect: false);
        }
    }

    void RenderViewportFrame(Gui gui)
    {
        if (processPlay?.IsActive == true)
        {
            if (childSession != processPlay.SessionId)
            {
                childSession = processPlay.SessionId;
                frame?.Dispose();
                frame = null;
                lastChildFrameReceived = 0;
                childInputEnabled = false;
                heldButtons.Clear();
                lastChildMouse = null;
                childSize = null;
            }
            UpdateTarget(gui);
            if (processPlay.IsReady && processPlay.State == PlayState.Playing
                && processPlay.FrameAge < TimeSpan.FromMilliseconds(500))
            {
                childInputEnabled = true;
                ForwardInput(gui, gui.CurrentNode.Rect, null);
            }
            else if (childInputEnabled)
            {
                ReleaseInput();
                childInputEnabled = false;
            }
            RenderChildFrame(gui);
            return;
        }
        UpdateTarget(gui);
        if (!PrepareFrame(gui))
        {
            return;
        }

        var rect = gui.CurrentNode.Rect;
        var (root, camera) = ResolveSource();
        if (root is null || camera is null || camera is CameraComponent { Node: null })
        {
            ReleaseInput();
            gui.DrawText(text.T("No camera in the scene."), ThemeTokens.Current.Text(12), ThemeTokens.Current.InkDim,
                centerInRect: false);
            return;
        }

        ResizeCamera(camera);
        ForwardInput(gui, rect, root);

        // As in the built game; a view without a scene camera keeps the Scene view's sky.
        service!.ClearColor = camera is CameraComponent cameraComponent
            ? (Vector4)cameraComponent.BackgroundColor
            : new Vector4(viewSettings.EmptySkyColor, 1f);

        overlayRoot = root;
        using var recording = playMode.State == PlayState.Playing
            ? frameProfiler?.BeginFrame(PlayFrameSource.Viewport) ?? playMode.BeginProfileFrame(PlayFrameSource.Viewport)
            : default;
        using var sample = Profiler.Sample("Game Viewport");
        using (Profiler.Sample("Scene Rendering"))
        {
            RenderGameFrame(root, camera, gui.Time.DeltaTime);
        }
        if (!service!.FrameRendered)
        {
            return;
        }
        using (Profiler.Sample("Pixel Readback"))
        {
            service!.CopyPixels(pixels);
        }

        using (Profiler.Sample("Image Copy"))
        {
            frame?.Dispose();
            frame = Snapshot(pixels, service.Width, service.Height);
        }
        DrawTarget(gui, rect);
    }

    void RenderGameFrame(Node root, ICamera camera, double interval)
    {
        var target = playMode.State == PlayState.Playing ? RenderStatisticsTargets.Find(root) : null;
        statisticsTarget = target;
        var collectPanelStatistics = ShowStatistics && playMode.State == PlayState.Playing;
        service!.CollectStatistics = target is not null || collectPanelStatistics;
        service.Render(root, interval, camera);
        if (target is not null)
        {
            target.SceneLoadMilliseconds = sceneTree.CurrentSceneLoadMilliseconds;
        }
        RenderStatisticsTargets.Record(target, service.FrameStats);
        if (collectPanelStatistics)
        {
            panelStatistics.Add(service.FrameStats);
        }
    }

    bool PrepareFrame(Gui gui)
    {
        if (failure is not null)
        {
            gui.DrawText(text.T(failure), ThemeTokens.Current.Text(12), ThemeTokens.Current.Error, centerInRect: false);
            return false;
        }
        return EnsureService((uint)viewFrame.RenderSize.X, (uint)viewFrame.RenderSize.Y);
    }

    void ResizeCamera(ICamera camera)
    {
        // A primary-camera change needs a new aspect ratio even when the viewport size is unchanged.
        if (camera is not CameraComponent component || ReferenceEquals(component, lastResizedCamera))
        {
            return;
        }

        component.Resize(service!.Width, service.Height);
        lastResizedCamera = component;
    }

    /// <summary>
    /// Resolves what this frame renders: the running session while one is active, otherwise the
    /// edited scene's own primary camera. The single switch between "preview" and "play".
    /// </summary>
    (Node? Root, ICamera? Camera) ResolveSource()
    {
        if (playMode.IsActive)
        {
            return (playMode.PlayRoot, playMode.ActiveCamera);
        }

        var root = sceneTree.EditorSceneRoot;
        return (root, root is null ? null : CameraComponent.FindPrimary(root));
    }

    /// <summary>The installed interface package's presenter, created on first use; null when the project has none.</summary>
    IUiPresenter? UiPresenter()
    {
        var services = playMode.Services;
        if (!ReferenceEquals(uiServices, services))
        {
            uiPresenter?.Dispose();
            uiPresenter = null;
            uiServices = services;
        }
        uiPresenter ??= UiPresenters.Find()?.Create(vulkan, playMode.Input, services);
        if (uiPresenter is not null)
        {
            uiPresenter.IsPlaying = playMode.State == PlayState.Playing;
        }

        return uiPresenter;
    }

    /// <summary>Creates the renderer on the first frame and follows the node's size after that.</summary>
    bool EnsureService(uint width, uint height)
    {
        try
        {
            if (service is null)
            {
                service = new SceneViewerService(vulkan, assets, width, height) { CaptureGpuSubmissions = true };
                service.OverlaySource = (w, h, dt) =>
                    overlayRoot is null ? null : UiPresenter()?.TryRenderOverlay(overlayRoot, (int)w, (int)h, dt);
                service.WorldUiSource = frameInfo =>
                    overlayRoot is null ? [] : UiPresenter()?.RenderWorldPanels(overlayRoot, frameInfo) ?? [];
            }
            else if (service.Width != width || service.Height != height)
            {
                service.Resize(width, height);
                lastResizedCamera = null;
            }
        }
        catch (Exception ex)
        {
            // A studio without a usable device still has to open its other panels.
            log.LogError(ex, "The game viewport could not start");
            failure = L("Game rendering is unavailable — see the log.");
            return false;
        }

        if (pixels.Length != width * height * 4)
        {
            pixels = new byte[width * height * 4];
        }

        return true;
    }

    // ── Input ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Pushes the panel's pointer into the session's input source while it is playing.
    /// </summary>
    void ForwardInput(Gui gui, Rect rect, Node? root)
    {
        if (processPlay?.IsActive == true)
        {
            var over = TryPointer(gui, rect, out var position);
            var active = over && gui.GetInteractable().OnHover();
            var sink = new ProcessPlayInputSink(processPlay);
            if (active)
            {
                if (lastChildMouse is not { } last || Vector2.DistanceSquared(last, position) > ChildMouseMoveThreshold)
                {
                    sink.MouseMove(position);
                    lastChildMouse = position;
                }
                if (gui.Input.MouseWheelDelta != 0f)
                {
                    sink.MouseScroll(gui.Input.MouseWheelDelta);
                }
            }
            DiffProcessButtons(gui.Input, active, sink);
            return;
        }

        if (playMode.State != PlayState.Playing)
        {
            ReleaseInput();
            if (root is not null)
            {
                PickOverlay(gui, rect, root);
            }
            return;
        }

        var input = gui.Input;
        var inside = TryPointer(gui, rect, out var render);
        var hovered = inside && gui.GetInteractable().OnHover();

        if (hovered)
        {
            playMode.Input.PushMouseMove(render);
            if (input.MouseWheelDelta != 0f)
            {
                playMode.Input.PushMouseScroll(input.MouseWheelDelta);
            }
        }

        DiffButtons(input, hovered);
    }

    /// <summary>
    /// Offers a left click that did not drag to the editor bricks' pickers while nothing plays; a click they leave
    /// alone does nothing, because this view never selects scene objects.
    /// </summary>
    void PickOverlay(Gui gui, Rect rect, Node root)
    {
        if (pickers is null || service is null)
        {
            return;
        }

        var input = gui.Input;
        var interactable = gui.GetInteractable();
        var inside = TryPointer(gui, rect, out var local);
        var phase = pickGesture.Update(button => button == ViewportButton.Left && inside && interactable.OnHold());
        if (phase == ViewportGesturePhase.Pressed)
        {
            pickPress = local;
            (pickAdditive, pickToggle) = ViewportSelectionInput.Modifiers(input);
        }
        else if (phase == ViewportGesturePhase.Released && pickGesture.Released == ViewportButton.Left
                 && ViewportSelectionInput.IsClick(pickPress, local))
        {
            pickers.TryPick(new ViewportPick(root, local, new Vector2(viewFrame.RenderSize.X, viewFrame.RenderSize.Y),
                ViewportPickSource.Game, pickAdditive, pickToggle, uiPresenter));
        }
    }

    void DiffButtons(IInputHandler input, bool active)
    {
        foreach (var button in GuinevereInputMap.Buttons)
        {
            var down = active && input.IsMouseButtonDown(button);
            if (down == heldButtons.Contains(button))
            {
                continue;
            }

            if (GuinevereInputMap.ToSilkMouseButton(button) is not { } mapped)
            {
                continue;
            }

            if (down)
            {
                heldButtons.Add(button);
                playMode.Input.PushMouseDown(mapped);
            }
            else
            {
                heldButtons.Remove(button);
                playMode.Input.PushMouseUp(mapped);
            }
        }
    }

    /// <summary>Releases mouse buttons when the viewport can no longer send pointer input.</summary>
    void ReleaseInput()
    {
        if (processPlay?.IsActive == true)
        {
            if (childInputEnabled)
            {
                _ = processPlay.ReleaseAllAsync();
            }
            childInputEnabled = false;
            heldButtons.Clear();
            return;
        }
        foreach (var button in heldButtons)
        {
            if (GuinevereInputMap.ToSilkMouseButton(button) is { } mapped)
            {
                playMode.Input.PushMouseUp(mapped);
            }
        }

        heldButtons.Clear();
    }

    /// <summary>Whichever camera just became the active one has to match the panel's current size.</summary>
    void OnPlayStateChanged(PlayState state)
    {
        if (state == PlayState.Playing && renderFailed)
        {
            try
            {
                service?.Dispose();
                service = null;
                lastResizedCamera = null;
                failure = null;
                renderFailed = false;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "The game viewport could not reset after a render failure");
            }
        }

        if (state == PlayState.Stopped)
        {
            uiPresenter?.Dispose();
            uiPresenter = null;
            uiServices = null;
        }
        lastResizedCamera = null;
        statisticsTarget?.Statistics.Clear();
        panelStatistics.Clear();
        ReleaseInput();
    }

    /// <summary>
    /// Wraps the read-back pixels as an image for this frame. The copy is what makes the buffer safe
    /// to overwrite on the next one; the GPU-shared path is the follow-up to this.
    /// </summary>
    static SKImage? Snapshot(byte[] buffer, uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return null;
        }

        var info = new SKImageInfo((int)width, (int)height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), info.RowBytes);
            return SKImage.FromPixelCopy(pixmap);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        playMode.StateChanged -= OnPlayStateChanged;

        ReleaseRenderTargets();
        statisticsDrawing?.Dispose();
        statisticsDrawing = null;
    }

    /// <summary>Whether the viewport currently holds its render target, which it builds on the first frame after a release.</summary>
    internal bool HasRenderTarget => service is not null;

    /// <summary>Releases the render service and frame buffers while the document is out of sight; the next render rebuilds them.</summary>
    public void Suspend()
    {
        ReleaseInput();
        ReleaseRenderTargets();
    }

    void ReleaseRenderTargets()
    {
        frame?.Dispose();
        frame = null;
        service?.Dispose();
        service = null;
        uiPresenter?.Dispose();
        uiPresenter = null;
        uiServices = null;
        overlayRoot = null;
        lastResizedCamera = null;
        pixels = [];
    }
}
