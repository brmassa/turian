namespace Gaya.Plugin.Turian;

/// <summary>
/// A preset fitted into the panel. Display is relative to the panel's top-left in panel pixels and may exceed the
/// panel (then it is clipped and centered); RenderSize is what the game renders at.
/// </summary>
readonly record struct GameViewFrame(Int2 RenderSize, Rect Display, SafeAreaInsets SafeArea, float Scale)
{
    /// <summary>Maps a panel-local point to render pixels.</summary>
    public Vector2 ToRender(Vector2 panelLocal) =>
        (panelLocal - new Vector2(Display.X, Display.Y)) * new Vector2(RenderSize.X, RenderSize.Y)
        / new Vector2(Display.W, Display.H);
}

/// <summary>Fits Game view presets into the panel.</summary>
static class GameViewLayout
{
    /// <summary>Smallest explicit display scale.</summary>
    public const float MinScale = 0.1f;

    /// <summary>Largest explicit display scale.</summary>
    public const float MaxScale = 4f;

    /// <summary>Whether the preset has a landscape/portrait swap (Resolution and Device).</summary>
    public static bool CanRotate(GameViewPreset preset) =>
        preset.Kind is GameViewPresetKind.Resolution or GameViewPresetKind.Device;

    /// <summary>
    /// Fits the preset into the panel; a null scale fits to the panel. Rotation swaps the size and turns the
    /// insets 90 degrees clockwise (natural portrait to landscape): Left = old Bottom, Top = old Left,
    /// Right = old Top, Bottom = old Right.
    /// </summary>
    public static GameViewFrame Compute(Vector2 panelSize, GameViewPreset preset, bool rotated, float? scale)
    {
        var panelW = MathF.Max(panelSize.X, 1f);
        var panelH = MathF.Max(panelSize.Y, 1f);
        rotated &= CanRotate(preset);
        float displayW, displayH, appliedScale = 1f;
        Int2 render;
        var insets = default(SafeAreaInsets);
        if (preset.Kind == GameViewPresetKind.Free)
        {
            render = new Int2(Math.Max((int)panelW, 1), Math.Max((int)panelH, 1));
            displayW = panelW;
            displayH = panelH;
        }
        else if (preset.Kind == GameViewPresetKind.Aspect)
        {
            var fitW = panelW;
            var fitH = fitW * preset.Height / preset.Width;
            if (fitH > panelH)
            {
                fitH = panelH;
                fitW = fitH * preset.Width / preset.Height;
            }
            render = new Int2(Math.Max((int)fitW, 1), Math.Max((int)fitH, 1));
            displayW = render.X;
            displayH = render.Y;
        }
        else
        {
            render = rotated ? new Int2(preset.Height, preset.Width) : new Int2(preset.Width, preset.Height);
            render = new Int2(Math.Max(render.X, 1), Math.Max(render.Y, 1));
            appliedScale = scale is { } explicitScale
                ? Math.Clamp(explicitScale, MinScale, MaxScale)
                : MathF.Min(panelW / render.X, panelH / render.Y);
            displayW = render.X * appliedScale;
            displayH = render.Y * appliedScale;
            var s = preset.SafeArea;
            insets = rotated ? new SafeAreaInsets(s.Bottom, s.Left, s.Top, s.Right) : s;
        }
        var display = new Rect((panelW - displayW) / 2f, (panelH - displayH) / 2f, displayW, displayH);
        return new GameViewFrame(render, display, insets, appliedScale);
    }
}
