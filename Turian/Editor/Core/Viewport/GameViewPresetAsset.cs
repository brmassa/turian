namespace Turian.Editor.Core;

/// <summary>How a project Game view preset constrains the render target.</summary>
public enum GameViewPresetAssetKind
{
    /// <summary>A fixed aspect ratio; Width and Height are ratio terms.</summary>
    Aspect,

    /// <summary>A fixed pixel resolution.</summary>
    Resolution,

    /// <summary>A device screen; Width and Height are pixels in portrait orientation.</summary>
    Device,
}

/// <summary>
/// A Game view preset shared with the team through the project. Insets and the cutout are in portrait pixels of
/// the device; the landscape insets, when enabled, replace the turned portrait ones.
/// </summary>
[CreateAssetMenu(fileName: "NewGameViewPreset", path: "Game View/Preset")]
[TypeId("5d1f0c3e-7a42-5b8e-9c16-3e4a8f2b7d90")]
public class GameViewPresetAsset : DataAsset
{
    /// <summary>How the preset constrains the render target.</summary>
    public GameViewPresetAssetKind Kind { get; set; } = GameViewPresetAssetKind.Device;

    /// <summary>Ratio width, or pixel width in portrait for a device.</summary>
    public int Width { get; set; } = 1080;

    /// <summary>Ratio height, or pixel height in portrait for a device.</summary>
    public int Height { get; set; } = 2400;

    /// <summary>Portrait pixels covered at the left edge.</summary>
    public int SafeAreaLeft { get; set; }

    /// <summary>Portrait pixels covered at the top edge.</summary>
    public int SafeAreaTop { get; set; }

    /// <summary>Portrait pixels covered at the right edge.</summary>
    public int SafeAreaRight { get; set; }

    /// <summary>Portrait pixels covered at the bottom edge.</summary>
    public int SafeAreaBottom { get; set; }

    /// <summary>Whether the landscape insets are given instead of turning the portrait ones.</summary>
    public bool HasLandscapeSafeArea { get; set; }

    /// <summary>Landscape (clockwise) pixels covered at the left edge.</summary>
    public int LandscapeLeft { get; set; }

    /// <summary>Landscape (clockwise) pixels covered at the top edge.</summary>
    public int LandscapeTop { get; set; }

    /// <summary>Landscape (clockwise) pixels covered at the right edge.</summary>
    public int LandscapeRight { get; set; }

    /// <summary>Landscape (clockwise) pixels covered at the bottom edge.</summary>
    public int LandscapeBottom { get; set; }

    /// <summary>The device screen corner radius in pixels.</summary>
    public float CornerRadius { get; set; }

    /// <summary>Whether the device has a notch or camera hole.</summary>
    public bool HasCutout { get; set; }

    /// <summary>Left edge of the cutout in portrait pixels.</summary>
    public float CutoutX { get; set; }

    /// <summary>Top edge of the cutout in portrait pixels.</summary>
    public float CutoutY { get; set; }

    /// <summary>Width of the cutout in pixels.</summary>
    public float CutoutWidth { get; set; }

    /// <summary>Height of the cutout in pixels.</summary>
    public float CutoutHeight { get; set; }

    /// <summary>Corner radius of the cutout in pixels.</summary>
    public float CutoutRadius { get; set; }
}
