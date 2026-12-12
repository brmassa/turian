namespace Gaya.Plugin.Turian;

/// <summary>
/// The target half of <see cref="GameViewport"/>: fits the selected resolution or device preset into the panel, draws
/// the letterbox, device frame and safe-area outline, maps the pointer into render pixels and reports the safe area to
/// the running game.
/// </summary>
sealed partial class GameViewport
{
    // Gap between the panel edge and the display, in logical pixels, that the device bezel occupies.
    const float BezelMargin = 6f;

    readonly GameViewSettings? gameView;
    readonly GameViewPresetCatalog? presets;
    GameDeviceScreenDrawing? screenDrawing;
    GameViewPreset viewPreset = GameViewPresets.Free;
    GameViewFrame viewFrame;
    bool drawsBezel;
    (Guid Session, SafeAreaInsets Insets)? sentSafeArea;

    /// <summary>The display scale of the last fitted frame: 1 for Free and Aspect, the shown scale for fixed sizes.</summary>
    internal float DisplayScale => viewFrame.Scale > 0f ? viewFrame.Scale : 1f;

    /// <summary>Maps a panel-local point to render pixels; false while the point is outside the display rectangle.</summary>
    /// <param name="frame">The fitted target.</param>
    /// <param name="local">The point relative to the panel's top-left.</param>
    /// <param name="render">The point in render pixels, valid even when outside.</param>
    /// <returns>True when the point lies inside the display rectangle.</returns>
    internal static bool TryMapPointer(GameViewFrame frame, Vector2 local, out Vector2 render)
    {
        render = frame.ToRender(local);
        var display = frame.Display;
        return local.X >= display.X && local.Y >= display.Y
            && local.X < display.X + display.W && local.Y < display.Y + display.H;
    }

    /// <summary>Fits the selected preset into the panel for the settings' orientation and scale.</summary>
    /// <param name="settings">The Game view settings; null means Free.</param>
    /// <param name="panel">The panel's size in pixels.</param>
    /// <param name="margin">Space kept free around the display for the device bezel.</param>
    /// <param name="preset">The selected preset when already looked up; null looks it up among the built-ins.</param>
    internal static GameViewFrame Fit(GameViewSettings? settings, Vector2 panel, float margin,
        GameViewPreset? preset = null)
    {
        preset ??= GameViewPresets.Find(settings?.PresetId);
        float? scale = settings is { FitToScreen: false } ? settings.Scale : null;
        var frame = GameViewLayout.Compute(panel - new Vector2(2f * margin), preset, settings?.Orientation ?? default, scale,
            settings?.LowPixelDensity ?? false);
        var display = frame.Display;
        return margin > 0f ? frame with { Display = new Rect(display.X + margin, display.Y + margin, display.W, display.H) } : frame;
    }

    /// <summary>Fits the preset into this frame's panel and tells the running game its screen and safe area.</summary>
    void UpdateTarget(Gui gui)
    {
        var rect = gui.CurrentNode.Rect;
        viewPreset = presets?.Find(gameView?.PresetId) ?? GameViewPresets.Find(gameView?.PresetId);
        drawsBezel = gameView is { ShowDeviceFrame: true } && viewPreset.Kind == GameViewPresetKind.Device;
        var margin = drawsBezel ? ThemeTokens.Current.Scale(BezelMargin) : 0f;
        viewFrame = Fit(gameView, new Vector2(rect.W, rect.H), margin, viewPreset);

        if (processPlay?.IsActive == true)
        {
            SyncChildSize(processPlay, viewFrame.RenderSize);
            SyncChildPresent(processPlay);
            SyncChildSafeArea(processPlay);
        }
        else if (playMode.IsActive && playMode.Services?.GetService<SafeAreaService>() is { } safeArea)
        {
            safeArea.SetScreen(viewFrame.RenderSize);
            safeArea.SetInsets(viewFrame.SafeArea);
        }
    }

    // Sent once a frame has arrived, which proves the worker's control loop is running, and again when the insets change.
    void SyncChildSafeArea(StudioPlayProcessSession session)
    {
        var next = (session.SessionId, viewFrame.SafeArea);
        if (!session.IsReady || lastChildFrameReceived == 0 || sentSafeArea == next)
        {
            return;
        }

        sentSafeArea = next;
        _ = session.SafeAreaAsync(viewFrame.SafeArea);
    }

    /// <summary>The pointer relative to the panel, mapped to render pixels; false while it is outside the display.</summary>
    bool TryPointer(Gui gui, Rect rect, out Vector2 render) =>
        TryMapPointer(viewFrame, new Vector2(gui.Input.MousePosition.X - rect.X, gui.Input.MousePosition.Y - rect.Y),
            out render);

    /// <summary>Draws the letterbox, the device bezel, the image and the safe-area outline into the panel.</summary>
    void DrawTarget(Gui gui, Rect rect)
    {
        var theme = ThemeTokens.Current;
        var offset = viewFrame.Display;
        var display = new Rect(rect.X + offset.X, rect.Y + offset.Y, offset.W, offset.H);
        if (viewPreset.Kind != GameViewPresetKind.Free)
        {
            gui.DrawRect(rect, theme.EditorArea);
        }

        // Render pixels to display pixels: differs from the preset scale when the game renders at low density.
        var displayScale = display.W / Math.Max(viewFrame.RenderSize.X, 1);
        var (radius, cutout, cutoutRadius) = GameDeviceScreenDrawing.Geometry(viewFrame, display, drawsBezel);
        if (drawsBezel)
        {
            var margin = theme.Scale(BezelMargin);
            var bezel = new Rect(display.X - margin, display.Y - margin, display.W + 2f * margin,
                display.H + 2f * margin);
            gui.DrawRect(bezel, theme.Background, radius + margin);
            gui.DrawRectBorder(bezel, theme.BorderStrong, 1f, radius + margin);
        }

        if (frame is not null && viewPreset.Kind == GameViewPresetKind.Device)
        {
            screenDrawing ??= new GameDeviceScreenDrawing();
            screenDrawing.Set(frame, display, radius, cutout, cutoutRadius);
            gui.CurrentNode.DrawList.Add(screenDrawing);
        }
        else if (frame is not null)
        {
            gui.DrawImage(frame, display);
        }

        if (viewPreset.Kind == GameViewPresetKind.Device && gameView is { ShowSafeArea: true })
        {
            var insets = viewFrame.SafeArea;
            gui.DrawRectBorder(new Rect(display.X + insets.Left * displayScale, display.Y + insets.Top * displayScale,
                display.W - (insets.Left + insets.Right) * displayScale,
                display.H - (insets.Top + insets.Bottom) * displayScale), theme.Info, 1f, 0f);
        }
    }
}
