namespace Gaya.Plugin.Turian;

/// <summary>What Play does to the Game panel when it starts.</summary>
public enum GamePlayMode
{
    /// <summary>Shows and focuses the Game panel.</summary>
    [EnumLabel("Play Focused")]
    Focused,

    /// <summary>Shows and focuses the Game panel and maximizes it until Play stops.</summary>
    [EnumLabel("Play Maximized")]
    Maximized,

    /// <summary>Leaves the panels as they are; the game then gets no keyboard capture.</summary>
    [EnumLabel("Play Unfocused")]
    Unfocused,
}

/// <summary>How the Game view turns a rotatable preset, as a device held in the hand.</summary>
public enum GameViewOrientation
{
    /// <summary>The preset's natural orientation.</summary>
    [EnumLabel("Portrait")]
    Portrait,

    /// <summary>A quarter turn counter-clockwise from natural: the device top, and its notch, ends on the left.</summary>
    [EnumLabel("Landscape Left")]
    LandscapeLeft,

    /// <summary>A half turn from natural.</summary>
    [EnumLabel("Portrait Upside Down")]
    PortraitUpsideDown,

    /// <summary>A quarter turn clockwise from natural: the device top, and its notch, ends on the right.</summary>
    [EnumLabel("Landscape Right")]
    LandscapeRight,
}

/// <summary>
/// The Game panel's preferences: the target resolution or device preset, its orientation and scale, the device
/// overlays and how Play treats the panel. Stored with the user and shared by every Game panel.
/// </summary>
[EditorSetting("Game View", Id = PageId, Description = "The Game panel's resolution, device preview and Play behavior.")]
public sealed class GameViewSettings
{
    /// <summary>The settings page's id, keying the stored values and the panel's change reports.</summary>
    public const string PageId = "gaya.turian.gameView";

    /// <summary>The id of the selected preset in the built-in list; Free when unknown.</summary>
    [EditorSetting("Preset")]
    public string PresetId { get; set; } = "free";

    /// <summary>How a rotatable preset is turned; ignored by Free and Aspect presets.</summary>
    [EditorSetting("Orientation")]
    public GameViewOrientation Orientation { get; set; }

    /// <summary>Whether the preset is scaled to fit the panel instead of using <see cref="Scale"/>.</summary>
    [EditorSetting("Fit to Screen")]
    public bool FitToScreen { get; set; } = true;

    /// <summary>The display scale used while <see cref="FitToScreen"/> is off.</summary>
    [EditorSetting("Scale", Description = "The scale used while Fit to Screen is off.")]
    [Range(GameViewLayout.MinScale, GameViewLayout.MaxScale)]
    public float Scale { get; set; } = 1f;

    /// <summary>Drags to a scale: stores it and leaves Fit to Screen, as the header slider does.</summary>
    /// <param name="scale">The scale the user chose.</param>
    internal void SetScale(float scale)
    {
        Scale = Math.Clamp(scale, GameViewLayout.MinScale, GameViewLayout.MaxScale);
        FitToScreen = false;
    }

    /// <summary>
    /// Switches Fit to Screen. Turning it off first stores the scale in effect, so the view does not jump to the old
    /// manual scale.
    /// </summary>
    /// <param name="fit">The new Fit to Screen state.</param>
    /// <param name="effectiveScale">The scale the view currently shows.</param>
    internal void SetFit(bool fit, float effectiveScale)
    {
        if (!fit && FitToScreen)
        {
            Scale = Math.Clamp(effectiveScale, GameViewLayout.MinScale, GameViewLayout.MaxScale);
        }

        FitToScreen = fit;
    }

    /// <summary>Whether a device preset draws its safe-area outline.</summary>
    [EditorSetting("Show Safe Area")]
    public bool ShowSafeArea { get; set; } = true;

    /// <summary>Whether a device preset draws a bezel around the screen.</summary>
    [EditorSetting("Show Device Frame")]
    public bool ShowDeviceFrame { get; set; } = true;

    /// <summary>Whether the game renders at half the preset's resolution, as on a low pixel density screen.</summary>
    [EditorSetting("Low Pixel Density")]
    public bool LowPixelDensity { get; set; }

    /// <summary>Whether the mouse acts as a finger on device presets.</summary>
    [EditorSetting("Emulate Touch")]
    public bool EmulateTouch { get; set; } = true;

    /// <summary>How Play treats the Game panel when it starts.</summary>
    [EditorSetting("Play Mode")]
    public GamePlayMode PlayMode { get; set; } = GamePlayMode.Focused;
}
