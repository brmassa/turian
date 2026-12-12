namespace Gaya.Plugin.Turian;

/// <summary>What Play does to the Game panel when it starts.</summary>
public enum GamePlayMode
{
    /// <summary>Shows and focuses the Game panel.</summary>
    Focused,

    /// <summary>Shows and focuses the Game panel and maximizes it until Play stops.</summary>
    Maximized,

    /// <summary>Leaves the panels as they are; the game then gets no keyboard capture.</summary>
    Unfocused,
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

    /// <summary>Whether a rotatable preset is shown in landscape/portrait swapped.</summary>
    [EditorSetting("Rotated")]
    public bool Rotated { get; set; }

    /// <summary>Whether the preset is scaled to fit the panel instead of using <see cref="Scale"/>.</summary>
    [EditorSetting("Fit to Screen")]
    public bool FitToScreen { get; set; } = true;

    /// <summary>The display scale used while <see cref="FitToScreen"/> is off.</summary>
    [EditorSetting("Scale")]
    public float Scale { get; set; } = 1f;

    /// <summary>Whether a device preset draws its safe-area outline.</summary>
    [EditorSetting("Show Safe Area")]
    public bool ShowSafeArea { get; set; } = true;

    /// <summary>Whether a device preset draws a bezel around the screen.</summary>
    [EditorSetting("Show Device Frame")]
    public bool ShowDeviceFrame { get; set; } = true;

    /// <summary>How Play treats the Game panel when it starts.</summary>
    [EditorSetting("Play Mode")]
    public GamePlayMode PlayMode { get; set; } = GamePlayMode.Focused;
}
