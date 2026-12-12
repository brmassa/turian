namespace Gaya.Plugin.Turian;

/// <summary>How a Game view preset constrains the render target.</summary>
enum GameViewPresetKind
{
    /// <summary>The render target follows the panel size.</summary>
    Free,

    /// <summary>A fixed aspect ratio filling as much of the panel as fits.</summary>
    Aspect,

    /// <summary>A fixed pixel resolution.</summary>
    Resolution,

    /// <summary>A device screen with safe-area insets and rounded corners.</summary>
    Device,
}

/// <summary>A rounded rectangle covering a notch or camera hole, in pixels of the screen it belongs to.</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Horizontal size.</param>
/// <param name="Height">Vertical size.</param>
/// <param name="Radius">Corner radius.</param>
readonly record struct GameViewCutout(float X, float Y, float Width, float Height, float Radius);

/// <summary>
/// A selectable Game view target. Width/Height are ratio terms for Aspect, pixels for Resolution, pixels in
/// portrait (natural) orientation for Device, and 0 for Free. SafeArea holds the device insets in pixels in natural
/// orientation, LandscapeSafeArea (when set) the insets given directly in the clockwise-rotated orientation;
/// CornerRadius is the device screen corner radius in pixels and Cutout the notch or camera hole in natural
/// orientation, both used to draw a frame. Custom marks a preset that comes from a project asset.
/// </summary>
sealed record GameViewPreset(string Id, string Name, GameViewPresetKind Kind, int Width, int Height,
    SafeAreaInsets SafeArea = default, float CornerRadius = 0f, SafeAreaInsets? LandscapeSafeArea = null,
    GameViewCutout? Cutout = null, bool Custom = false);

/// <summary>The built-in Game view presets, ordered Free, aspects, resolutions, devices.</summary>
static partial class GameViewPresets
{
    /// <summary>The built-in presets in menu order.</summary>
    public static IReadOnlyList<GameViewPreset> BuiltIn { get; } =
    [
        new("free", L("Free Aspect"), GameViewPresetKind.Free, 0, 0),
        new("aspect-16-9", L("16:9"), GameViewPresetKind.Aspect, 16, 9),
        new("aspect-16-10", L("16:10"), GameViewPresetKind.Aspect, 16, 10),
        new("aspect-4-3", L("4:3"), GameViewPresetKind.Aspect, 4, 3),
        new("aspect-21-9", L("21:9"), GameViewPresetKind.Aspect, 21, 9),
        new("res-1920x1080", L("Full HD (1920x1080)"), GameViewPresetKind.Resolution, 1920, 1080),
        new("res-1366x768", L("WXGA (1366x768)"), GameViewPresetKind.Resolution, 1366, 768),
        new("res-2560x1440", L("QHD (2560x1440)"), GameViewPresetKind.Resolution, 2560, 1440),
        new("res-3840x2160", L("4K UHD (3840x2160)"), GameViewPresetKind.Resolution, 3840, 2160),
        new("res-1280x720", L("HD (1280x720)"), GameViewPresetKind.Resolution, 1280, 720),
        new("phone-notch", L("Phone, notch (1170x2532)"), GameViewPresetKind.Device, 1170, 2532,
            new SafeAreaInsets(0, 141, 0, 102), 141f, new SafeAreaInsets(141, 0, 141, 63),
            new GameViewCutout(271, 0, 628, 90, 45)),
        new("phone-punch", L("Phone, punch-hole (1080x2400)"), GameViewPresetKind.Device, 1080, 2400,
            new SafeAreaInsets(0, 110, 0, 48), 100f, new SafeAreaInsets(0, 0, 110, 48),
            new GameViewCutout(502, 17, 76, 76, 38)),
        new("phone-compact", L("Phone, compact (750x1334)"), GameViewPresetKind.Device, 750, 1334,
            new SafeAreaInsets(0, 40, 0, 0), 0f, new SafeAreaInsets(0, 0, 0, 0)),
        new("tablet-4-3", L("Tablet 4:3 (1536x2048)"), GameViewPresetKind.Device, 1536, 2048,
            new SafeAreaInsets(0, 40, 0, 0), 0f, new SafeAreaInsets(0, 40, 0, 0)),
        new("tablet-modern", L("Tablet (1640x2360)"), GameViewPresetKind.Device, 1640, 2360,
            new SafeAreaInsets(0, 48, 0, 40), 36f, new SafeAreaInsets(0, 48, 0, 40)),
        new("handheld-16-10", L("Handheld PC 16:10 (800x1280 portrait)"), GameViewPresetKind.Device, 800, 1280),
    ];

    /// <summary>The free-aspect preset.</summary>
    public static GameViewPreset Free => BuiltIn[0];

    /// <summary>The preset with the id, or Free when the id is null or unknown.</summary>
    public static GameViewPreset Find(string? id) => Find(id, BuiltIn);

    /// <summary>The preset with the id in <paramref name="all"/>, or Free when the id is null or unknown.</summary>
    public static GameViewPreset Find(string? id, IReadOnlyList<GameViewPreset> all) =>
        all.FirstOrDefault(p => p.Id == id) ?? Free;
}
