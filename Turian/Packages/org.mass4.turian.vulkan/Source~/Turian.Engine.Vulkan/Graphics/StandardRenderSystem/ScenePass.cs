namespace Turian.Engine.Core;

/// <summary>What a pass draws geometry for, which fixes its attachments and shaders.</summary>
enum ScenePass
{
    /// <summary>The lit main pass: HDR colour and depth, with the device's samples.</summary>
    Scene,

    /// <summary>A main pass draw over its own prepass depth: it tests for equal or nearer and writes none.</summary>
    SceneAfterPrepass,

    /// <summary>A probe capture: the lit shader into one HDR sample and depth.</summary>
    Capture,

    /// <summary>Normal, roughness and depth, with the device's samples for the camera.</summary>
    Prepass,

    /// <summary>Depth only, one sample.</summary>
    Shadow,
}

/// <summary>The attachments of each <see cref="ScenePass"/>, which pipelines and render targets both follow.</summary>
static class ScenePasses
{
    /// <summary>The prepass attachment: oct normal in rg, roughness in b.</summary>
    public const Format NormalRoughnessFormat = Format.A2B10G10R10UnormPack32;

    /// <summary>The depth format of every shadow map.</summary>
    public const Format ShadowFormat = Format.D32Sfloat;

    /// <summary>The colour format, or <see cref="Format.Undefined"/> for depth only.</summary>
    public static Format Color(ScenePass pass) => pass switch
    {
        ScenePass.Scene or ScenePass.SceneAfterPrepass or ScenePass.Capture => HdrTarget.Format,
        ScenePass.Prepass => NormalRoughnessFormat,
        _ => Format.Undefined,
    };

    /// <summary>The depth format.</summary>
    public static Format Depth(ScenePass pass, Device device) =>
        pass == ScenePass.Shadow ? ShadowFormat : device.FindDepthFormat();

    /// <summary>The samples per pixel.</summary>
    public static SampleCountFlags Samples(ScenePass pass, Device device) =>
        pass is ScenePass.Scene or ScenePass.SceneAfterPrepass or ScenePass.Prepass
            ? device.MsaaSamples
            : SampleCountFlags.Count1Bit;
}
