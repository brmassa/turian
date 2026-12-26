namespace Gaya.Plugin.Turian;

/// <summary>
/// Renders the open scene into a Guinevere layout node and routes the node's pointer and keyboard
/// input to the editor camera, the transform gizmo and scene picking. The Guinevere counterpart of
/// StudioA's <c>SceneViewerControl</c>: every navigation and gizmo decision still belongs to
/// <see cref="SceneCameraController"/> and <see cref="TransformGizmo"/> in <c>Editor.Core</c>.
/// </summary>
sealed partial class SceneViewport : IDisposable
{
    /// <summary>Longest edge of the selected camera's picture-in-picture preview.</summary>
    const int previewMaxWidth = 240;

    const float previewMargin = 12f;

    readonly Vulkan vulkan;
    readonly AssetDatabase assets;
    readonly SceneTreeController sceneTree;
    readonly NodeInspectorController inspector;
    readonly GizmoDrawerCatalog gizmos;
    readonly PlayModeService playMode;
    readonly EditorCameraSettings cameraSettings;
    readonly LayerFilter layers;
    readonly ILogger log;
    readonly UndoService undo;
    readonly SceneGridSettings gridSettings;
    readonly SceneOrientationWidget orientationWidget = new();
    readonly Func<bool> isActive;
    readonly ViewportPickerCatalog? pickers;

    readonly HashSet<int> heldKeys = [];

    ViewportCameraPose? releasedPose;
    bool selectionStale = true;

    SceneViewerService? service;
    SceneCameraController? controller;
    IUiPresenter? uiPresenter;
    Node? overlayRoot;
    string? failure;

    byte[] pixels = [];
    SKImage? frame;

    SceneViewerService? previewService;
    CameraComponent? previewCamera;
    byte[] previewPixels = [];
    SKImage? previewFrame;

    Action<object>? mutateNode;
    bool showGizmoCursor;

    /// <summary>Creates the viewport and follows the framing requests the scene tree raises.</summary>
    /// <param name="vulkan">Shared device the offscreen target is allocated from.</param>
    /// <param name="assets">The asset database materials and textures are read from.</param>
    /// <param name="sceneTree">Supplies the hierarchy to render and raises framing requests.</param>
    /// <param name="inspector">Receives picks and supplies the node the gizmo transforms.</param>
    /// <param name="gizmos">Resolves the per-component gizmo drawers.</param>
    /// <param name="playMode">Keeps transform handles and picking out of a running session.</param>
    /// <param name="cameraSettings">How the free camera responds to input.</param>
    /// <param name="log">Where an unusable device is reported.</param>
    /// <param name="undo">Records a whole gizmo drag as one step.</param>
    /// <param name="layers">Resolves the current project's named rendering layers.</param>
    /// <param name="isActive">
    /// Whether this viewport's document is the active one. Selection and framing requests are global, so only the
    /// active document's viewport follows them; null means always.
    /// </param>
    /// <param name="pickers">Lets editor bricks handle a selection click before the scene pick; null means none.</param>
    /// <param name="localization">Translates the viewport's messages and its toolbar; null means English.</param>
    /// <param name="types">What assets become when they are dropped; null means the built-in rules.</param>
    public SceneViewport(
        Vulkan vulkan,
        AssetDatabase assets,
        SceneTreeController sceneTree,
        NodeInspectorController inspector,
        GizmoDrawerCatalog gizmos,
        PlayModeService playMode,
        EditorCameraSettings cameraSettings,
        ILogger log,
        UndoService undo,
        LayerFilter? layers = null,
        Func<bool>? isActive = null,
        ViewportPickerCatalog? pickers = null,
        StudioLocalization? localization = null,
        AssetTypeCatalog? types = null)
    {
        Text = localization ?? new StudioLocalization();
        this.pickers = pickers;
        this.isActive = isActive ?? (static () => true);
        this.vulkan = vulkan;
        this.assets = assets;
        this.sceneTree = sceneTree;
        this.inspector = inspector;
        this.gizmos = gizmos;
        this.playMode = playMode;
        this.cameraSettings = cameraSettings;
        this.log = log;
        this.undo = undo;
        this.layers = layers ?? new LayerFilter();
        gridSettings = cameraSettings.Grid;
        Gizmo.Settings = cameraSettings.Gizmos;
        Gizmo.ViewSettings = cameraSettings.View;

        surfaces = new SceneSurfacePicker(id => new ModelAsset { Id = id }.ReadGeometry(assets));
        assets.AssetReimported += surfaces.Invalidate;
        this.types = types ?? new AssetTypeCatalog();
        drops = new SceneAssetDrops(this.types, GayaPlugin.ViewportPanelId, assets, sceneTree);
        sceneTree.FrameNodeRequested += OnFrameNodeRequested;
        inspector.SelectionChanged += OnSelectionChanged;

        Gizmo.DragStarted += OnGizmoDragStarted;
        Gizmo.DragEnded += OnGizmoDragEnded;
        Gizmo.TransformEdited += NotifyGizmoMutation;
        Gizmo.FreeMoveOverride = OnFreeMove;
    }

    /// <summary>Translates the viewport and toolbar text into the Studio language.</summary>
    internal StudioLocalization Text { get; }

    /// <summary>The interactive transform gizmo, so the panel's toolbar can drive its mode and snap.</summary>
    public TransformGizmo Gizmo { get; } = new();

    /// <summary>The lighting term this Scene view shows; a view aid that is never saved.</summary>
    public LightingDebugView DebugView
    {
        get;
        set
        {
            field = value;
            if (service is not null)
            {
                service.DebugView = value;
            }
        }
    }

    /// <summary>The live settings shared by the toolbar and Settings pages.</summary>
    public EditorCameraSettings Settings => cameraSettings;

    /// <summary>The rendering layer definitions supplied by the current project settings.</summary>
    public IReadOnlyList<LayerSlot> RenderLayers => layers.Settings.RenderLayers;

    /// <summary>Gets whether the Scene camera is using orthographic projection.</summary>
    public bool IsOrthographic => controller?.Camera.IsOrthographic ?? false;

    /// <summary>Changes projection while retaining the selected object's framing.</summary>
    public void ToggleProjection() => controller?.ToggleProjection(inspector.SelectedNode?.GlobalTransform.Position);

    /// <summary>Moves the camera once along a command palette direction.</summary>
    public void MoveCamera(int direction)
    {
        if (direction < 0 || direction >= SceneNavigationBindings.Directions.Length)
        {
            return;
        }

        controller?.ApplyKeyboardMovement([direction], 0.1f, 0, 1, 2, 3, 4, 5);
    }

    /// <summary>The submitted and culled submesh counts from the scene viewport's latest frame.</summary>
    public RenderCullingStats CullingStats => service?.CullingStats ?? default;

    Vector2 ViewportSize => new(service?.Width ?? 0, service?.Height ?? 0);

    /// <summary>
    /// Builds feedback nodes during layout and draws the scene during the render pass using the resolved rectangle.
    /// Input is processed only in the render pass.
    /// </summary>
    /// <param name="gui">The GUI for this frame.</param>
    public void Render(Gui gui)
    {
        if (selectionStale && isActive())
        {
            SyncSelection();
        }

        if (gui.Pass != Pass.Pass2Render)
        {
            DrawGestureFeedback(gui);
            orientationWidget.Render(gui, controller, inspector.SelectedNode, cameraSettings.Gizmos);
            return;
        }

        if (failure is not null)
        {
            gui.DrawText(Text.T(failure), ThemeTokens.Current.Text(12), ThemeTokens.Current.Error, centerInRect: false);
            return;
        }

        var rect = gui.CurrentNode.Rect;
        var width = (uint)Math.Max(1f, rect.W);
        var height = (uint)Math.Max(1f, rect.H);
        if (!EnsureService(width, height))
        {
            return;
        }

        orientationWidget.Render(gui, controller, inspector.SelectedNode, cameraSettings.Gizmos);
        ApplyGizmoTheme(ThemeTokens.Current);
        HandleInput(gui, rect);
        var drop = OfferAssetDrop(gui, rect);
        try
        {
            RenderFrame(gui, rect);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The scene viewport failed to render");
            failure = L("Scene rendering failed — see the log.");
            gui.DrawText(Text.T(failure), ThemeTokens.Current.Text(12), ThemeTokens.Current.Error, centerInRect: false);
        }
        // The real model is the preview, so the indicator draws only the border and leaves the picture untinted.
        gui.DrawDropIndicator(drop, style: new DropIndicatorStyle(FillAlpha: 0));
        DrawGestureFeedback(gui);
    }

    /// <summary>Takes the transform handle colors from the theme.</summary>
    void ApplyGizmoTheme(ThemeTokens theme)
    {
        Gizmo.HoverColor = ViewportThemeTokens.Vector(theme, ViewportThemeTokens.GizmoHover, Gizmo.HoverColor);
        Gizmo.CenterColor = ViewportThemeTokens.Vector(theme, ViewportThemeTokens.GizmoCenter, Gizmo.CenterColor);
        Gizmo.DragColor = ViewportThemeTokens.Vector(theme, ViewportThemeTokens.GizmoDrag, Gizmo.DragColor);
    }

    void DrawGestureFeedback(Gui gui)
    {
        var text = Gizmo.IsDragging && Gizmo.HandleMode == TransformGizmoMode.Rotate
            ? $"{Gizmo.RotationDegrees:0.#}°" : string.Empty;
        using (gui.Node(120f, 24f, "scene/rotationFeedback").Absolute(12f, 12f).Enter())
        {
            gui.DrawText(text, ThemeTokens.Current.Text(13), ThemeTokens.Current.Ink, centerInRect: false);
        }

        var pointer = gui.Input.MousePosition;
        using (gui.Node(24f, 24f, "scene/gizmoCursor").AbsoluteScreen(pointer.X - 12f, pointer.Y - 12f)
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            if (showGizmoCursor)
            {
                gui.ThemedIcon(Icons.SceneMove, ThemeTokens.Current.Text(18));
            }
        }
    }

    /// <summary>The installed interface package's presenter, created on first use; null when the project has none.</summary>
    IUiPresenter? UiPresenter() => uiPresenter ??= UiPresenters.Find()?.Create(vulkan, null, null);

    /// <summary>Creates the renderer on the first frame and follows the node's size after that.</summary>
    bool EnsureService(uint width, uint height)
    {
        try
        {
            if (service is null)
            {
                service = new SceneViewerService(vulkan, assets, width, height) { DebugView = DebugView };
                service.NodeFilter = cameraSettings.View.IsVisible;
                service.OnPopulateGizmos = PopulateGizmos;
                service.OverlaySource = (w, h, dt) =>
                    overlayRoot is null || !cameraSettings.View.IsVisible(overlayRoot) || !cameraSettings.Gizmos.ShowOverlay
                        ? null
                        : UiPresenter()?.TryRenderOverlay(overlayRoot, (int)w, (int)h, dt);
                service.WorldUiSource = frameInfo =>
                    overlayRoot is null || !cameraSettings.View.IsVisible(overlayRoot)
                        ? [] : UiPresenter()?.RenderWorldPanels(overlayRoot, frameInfo) ?? [];
                controller = new SceneCameraController(service.Camera);
                releasedPose?.Apply(controller);
                releasedPose = null;
            }
            else if (service.Width != width || service.Height != height)
            {
                service.Resize(width, height);
            }
        }
        catch (Exception ex)
        {
            // A studio without a usable device still has to open its other panels.
            log.LogError(ex, "The scene viewport could not start");
            failure = L("Scene rendering is unavailable — see the log.");
            return false;
        }

        if (pixels.Length != width * height * 4)
        {
            pixels = new byte[width * height * 4];
        }

        return true;
    }

    // ── Input ───────────────────────────────────────────────────────────────

    // ── Frame ───────────────────────────────────────────────────────────────

    void RenderFrame(Gui gui, Rect rect)
    {
        var dt = gui.Time.DeltaTime;

        controller!.ApplyKeyboardMovement(
            heldKeys, dt,
            moveForward: 0, moveBackward: 1, moveLeft: 2, moveRight: 3, moveUp: 4, moveDown: 5);

        overlayRoot = sceneTree.CurrentSceneRoot ?? service!.EditorOverlayRoot;
        service!.Render(overlayRoot, dt);
        if (!service.FrameRendered)
        {
            return;
        }
        service.CopyPixels(pixels);

        frame?.Dispose();
        frame = Snapshot(pixels, service.Width, service.Height);
        if (frame is not null)
        {
            gui.DrawImage(frame, rect);
        }

        DrawMarquee(gui, rect);

        RenderPreview(gui, rect, dt);
    }

    /// <summary>
    /// Draws the selected node's camera into the corner. Renders the hierarchy the view shows and never resizes the
    /// camera it borrows.
    /// </summary>
    void RenderPreview(Gui gui, Rect rect, float dt)
    {
        if (previewService is null || previewCamera is null || previewCamera.Node is null
            || sceneTree.CurrentSceneRoot is not { } root)
        {
            return;
        }

        previewService.Render(root, dt, previewCamera);
        if (!previewService.FrameRendered)
        {
            return;
        }
        previewService.CopyPixels(previewPixels);

        previewFrame?.Dispose();
        previewFrame = Snapshot(previewPixels, previewService.Width, previewService.Height);
        if (previewFrame is null)
        {
            return;
        }

        var target = new Rect(
            rect.X + rect.W - previewMargin - previewService.Width,
            rect.Y + rect.H - previewMargin - previewService.Height,
            previewService.Width,
            previewService.Height);

        gui.DrawImage(previewFrame, target);
        gui.DrawRectBorder(target, ThemeTokens.Current.GetColor(ViewportThemeTokens.PreviewBorder, GuiColor.White));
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

    // ── Gizmos ──────────────────────────────────────────────────────────────

    void PopulateGizmos(Gizmos g)
    {
        if (service is null)
        {
            return;
        }

        GroundGrid.Draw(g, service.Camera.Position, gridSettings, cameraSettings.Gizmos);

        if (!cameraSettings.Gizmos.Visible)
        {
            return;
        }

        foreach (var selected in inspector.SelectedNodes)
        {
            if (!cameraSettings.View.IsVisible(selected))
            {
                continue;
            }
            foreach (var component in selected.Components)
            {
                foreach (var drawer in gizmos.GetDrawers(component.GetType()))
                {
                    drawer.DrawGizmos(g, component);
                }
            }
        }

        if (!playMode.IsActive)
        {
            Gizmo.Draw(g, service.Camera, ViewportSize);
            DrawVertexSnap(g);
        }
    }

    void OnGizmoDragStarted()
    {
        undo.BeginGesture();
        BeginSnapDrag();
        mutateNode = inspector.CreateMutationNotifier();
    }

    void OnGizmoDragEnded()
    {
        NotifyGizmoMutation();
        mutateNode = null;
        EndSnapDrag();
        undo.EndGesture();
    }

    void NotifyGizmoMutation()
    {
        foreach (var node in inspector.SelectedNodes)
        {
            mutateNode?.Invoke(node);
        }
    }

    void OnFrameNodeRequested(Node node, FrameNodeOptions options)
    {
        if (controller is null || !isActive())
        {
            return;
        }

        if (options.MatchRotation && node.GetComponent<CameraComponent>() is { } camera)
        {
            controller.Camera.Yaw = camera.Yaw;
            controller.Camera.Pitch = camera.Pitch;
        }

        controller.FrameNode(node);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        assets.AssetReimported -= surfaces.Invalidate;
        sceneTree.FrameNodeRequested -= OnFrameNodeRequested;
        inspector.SelectionChanged -= OnSelectionChanged;
        Gizmo.DragStarted -= OnGizmoDragStarted;
        Gizmo.DragEnded -= OnGizmoDragEnded;
        Gizmo.TransformEdited -= NotifyGizmoMutation;

        ReleaseRenderTargets();
    }
}
