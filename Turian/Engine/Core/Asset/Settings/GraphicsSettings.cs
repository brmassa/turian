namespace Turian.Engine.Core;

/// <summary>Project-wide rendering and texture defaults.</summary>
[CreateAssetMenu(fileName: "GraphicsSettings", path: "Settings/Graphics Settings")]
[TypeId("4af10a42-b4f9-5694-aa3b-f96a8f7f23aa")]
public class GraphicsSettings : ProjectSettingsAsset
{
    /// <summary>MSAA sample count the renderer asks the device for; <see cref="DefaultMsaaSamples"/> by default.</summary>
    public const int DefaultMsaaSamples = 4;

    /// <summary>
    /// Requested MSAA sample count; the device caps it at the highest count both its color and depth
    /// attachments support. Defaults to 4× — a good trade-off on desktop and tile-based mobile GPUs.
    /// </summary>
    public int MsaaSamples { get; set; } = DefaultMsaaSamples;

    /// <summary>
    /// Default longest edge textures are imported at, or <c>0</c> for the source resolution. Stamped
    /// into each texture's meta when it is first imported, and overridable per texture. Applied by
    /// dropping leading mip levels, so it shrinks the cache as well as VRAM.
    /// </summary>
    public int TextureMaxResolution { get; set; }

    /// <summary>
    /// Runs Vulkan with its validation layer and logs what it reports. Slows rendering, so it is off by default;
    /// where the layer is not installed the game logs a warning and runs without it.
    /// </summary>
    public bool ValidationLayers { get; set; }

    /// <summary>Quality of the shadows lights cast.</summary>
    public RenderQuality ShadowQuality { get; set; } = RenderQuality.High;

    /// <summary>Quality of the screen-space darkening of crevices and contacts.</summary>
    public RenderQuality AmbientOcclusion { get; set; } = RenderQuality.Medium;

    /// <summary>Quality of the reflections traced against the screen.</summary>
    public RenderQuality ScreenSpaceReflections { get; set; } = RenderQuality.Medium;

    /// <summary>Quality of the indirect light bounced by irradiance volumes and reflection probes.</summary>
    public RenderQuality GlobalIllumination { get; set; } = RenderQuality.Medium;

    /// <summary>
    /// Averages frames that sample the scene at slightly different points, which also calms edges inside textures and
    /// highlights that <see cref="MsaaSamples"/> cannot. It may replace multisampling; phones ignore it.
    /// </summary>
    public bool TemporalAntialiasing { get; set; }

    /// <summary>The share of the scene's light that spreads around bright surfaces; 0 turns the glow off.</summary>
    [Range(0, 1)]
    public float Bloom { get; set; } = 0.05f;

    /// <summary>The curve that maps the scene's HDR colours to the display.</summary>
    public Tonemapper Tonemapper { get; set; } = Tonemapper.Aces;

    /// <summary>Multiplies the scene's light before the tone mapper.</summary>
    public float Exposure { get; set; } = 1f;

    /// <summary>How far from the camera, in metres, directional lights cast shadows.</summary>
    public float ShadowDistance { get; set; } = 100f;
}
