namespace Gaya.Plugin.Turian;

/// <summary>
/// A preset fitted into the panel. Display is relative to the panel's top-left in panel pixels and may exceed the
/// panel (then it is clipped and centered); RenderSize is what the game renders at. SafeArea, Cutout and CornerRadius
/// are in render pixels, with the cutout and insets already turned to the frame's orientation.
/// </summary>
readonly record struct GameViewFrame(Int2 RenderSize, Rect Display, SafeAreaInsets SafeArea, float Scale,
    GameViewCutout? Cutout = null, float CornerRadius = 0f)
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
    /// The orientation a preset really shows: Free and Aspect only have Portrait, and a Resolution (which has no
    /// insets to turn) shows PortraitUpsideDown as Portrait and LandscapeLeft as LandscapeRight.
    /// </summary>
    public static GameViewOrientation Effective(GameViewPreset preset, GameViewOrientation orientation) =>
        !CanRotate(preset) ? GameViewOrientation.Portrait
        : preset.Kind != GameViewPresetKind.Resolution ? orientation
        : orientation is GameViewOrientation.LandscapeLeft or GameViewOrientation.LandscapeRight
            ? GameViewOrientation.LandscapeRight : GameViewOrientation.Portrait;

    /// <summary>The orientation one quarter turn clockwise from the current one, the way the header button rotates.</summary>
    public static GameViewOrientation NextOrientation(GameViewPreset preset, GameViewOrientation orientation) =>
        Effective(preset, orientation) switch
        {
            GameViewOrientation.Portrait => GameViewOrientation.LandscapeRight,
            GameViewOrientation.LandscapeRight when preset.Kind == GameViewPresetKind.Resolution =>
                GameViewOrientation.Portrait,
            GameViewOrientation.LandscapeRight => GameViewOrientation.PortraitUpsideDown,
            GameViewOrientation.PortraitUpsideDown => GameViewOrientation.LandscapeLeft,
            _ => GameViewOrientation.Portrait,
        };

    /// <summary>
    /// The English name of the orientation the preset shows: the device orientation for a Device, and the actual
    /// shape (Landscape or Portrait) for a Resolution.
    /// </summary>
    public static string OrientationName(GameViewPreset preset, GameViewOrientation orientation)
    {
        var effective = Effective(preset, orientation);
        if (preset.Kind != GameViewPresetKind.Resolution)
        {
            return effective switch
            {
                GameViewOrientation.LandscapeLeft => "Landscape Left",
                GameViewOrientation.PortraitUpsideDown => "Portrait Upside Down",
                GameViewOrientation.LandscapeRight => "Landscape Right",
                _ => "Portrait",
            };
        }

        var swapped = effective == GameViewOrientation.LandscapeRight;
        var wide = swapped ? preset.Height >= preset.Width : preset.Width >= preset.Height;
        return wide ? "Landscape" : "Portrait";
    }

    /// <summary>
    /// Fits the preset into the panel; a null scale fits to the panel. A landscape orientation swaps the size.
    /// LandscapeRight (a quarter turn clockwise, notch on the right) turns the insets 90 degrees clockwise:
    /// Left = old Bottom, Top = old Left, Right = old Top, Bottom = old Right; a preset's landscape insets replace
    /// that turn. LandscapeLeft (counter-clockwise, notch on the left) mirrors those landscape insets left to right,
    /// the system bar staying at the bottom, or turns the natural ones the other way: Left = old Top, Top = old Right,
    /// Right = old Bottom, Bottom = old Left. PortraitUpsideDown keeps the size and maps (L, T, R, B) to (R, B, L, T).
    /// The cutout turns with the screen, the corner radius does not. With <paramref name="lowDensity"/> the render
    /// size is halved (rounded up) while the display stays, and insets, cutout and corner radius shrink with it.
    /// </summary>
    public static GameViewFrame Compute(Vector2 panelSize, GameViewPreset preset, GameViewOrientation orientation,
        float? scale, bool lowDensity = false)
    {
        var panelW = MathF.Max(panelSize.X, 1f);
        var panelH = MathF.Max(panelSize.Y, 1f);
        orientation = Effective(preset, orientation);
        var rotated = orientation is GameViewOrientation.LandscapeLeft or GameViewOrientation.LandscapeRight;
        float displayW, displayH, appliedScale = 1f;
        Int2 render;
        var insets = default(SafeAreaInsets);
        GameViewCutout? cutout = null;
        var corner = 0f;
        var density = lowDensity ? 0.5f : 1f;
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
            insets = OrientInsets(preset, orientation);
            cutout = OrientCutout(preset, orientation);
            corner = preset.CornerRadius;
        }
        var display = new Rect((panelW - displayW) / 2f, (panelH - displayH) / 2f, displayW, displayH);
        if (lowDensity)
        {
            render = new Int2(Math.Max((render.X + 1) / 2, 1), Math.Max((render.Y + 1) / 2, 1));
            insets = new SafeAreaInsets(Half(insets.Left), Half(insets.Top), Half(insets.Right), Half(insets.Bottom));
            cutout = cutout is { } c ? new GameViewCutout(c.X * density, c.Y * density, c.Width * density,
                c.Height * density, c.Radius * density) : null;
            corner *= density;
        }
        return new GameViewFrame(render, display, insets, appliedScale, cutout, corner);
    }

    // Rounds up so a halved inset never uncovers part of the original one.
    static int Half(int value) => (value + 1) / 2;

    // The device insets for the orientation, in render pixels of the turned screen.
    static SafeAreaInsets OrientInsets(GameViewPreset preset, GameViewOrientation orientation)
    {
        var s = preset.SafeArea;
        return orientation switch
        {
            GameViewOrientation.LandscapeRight =>
                preset.LandscapeSafeArea ?? new SafeAreaInsets(s.Bottom, s.Left, s.Top, s.Right),
            GameViewOrientation.LandscapeLeft => preset.LandscapeSafeArea is { } l
                ? new SafeAreaInsets(l.Right, l.Top, l.Left, l.Bottom)
                : new SafeAreaInsets(s.Top, s.Right, s.Bottom, s.Left),
            GameViewOrientation.PortraitUpsideDown => new SafeAreaInsets(s.Right, s.Bottom, s.Left, s.Top),
            _ => s,
        };
    }

    // The notch or camera hole turned with the screen; the natural screen is preset.Width wide and preset.Height tall.
    static GameViewCutout? OrientCutout(GameViewPreset preset, GameViewOrientation orientation)
    {
        if (preset.Cutout is not { } c)
        {
            return null;
        }

        return orientation switch
        {
            // Clockwise: (x, y) becomes (H - y - h, x).
            GameViewOrientation.LandscapeRight =>
                new GameViewCutout(preset.Height - c.Y - c.Height, c.X, c.Height, c.Width, c.Radius),
            // Counter-clockwise: (x, y) becomes (y, W - x - w).
            GameViewOrientation.LandscapeLeft =>
                new GameViewCutout(c.Y, preset.Width - c.X - c.Width, c.Height, c.Width, c.Radius),
            GameViewOrientation.PortraitUpsideDown => new GameViewCutout(preset.Width - c.X - c.Width,
                preset.Height - c.Y - c.Height, c.Width, c.Height, c.Radius),
            _ => c,
        };
    }
}
