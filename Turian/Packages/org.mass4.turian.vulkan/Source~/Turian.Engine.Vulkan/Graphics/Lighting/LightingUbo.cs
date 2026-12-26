namespace Turian.Engine.Core;

/// <summary>Five matrices: the camera's shadow cascades and the one covering the probe captures.</summary>
[InlineArray(LightingUbo.Cascades)]
struct CascadeMatrices
{
    Matrix4x4 first;
}

/// <summary>One vector per shadow cascade.</summary>
[InlineArray(LightingUbo.Cascades)]
struct CascadeInfos
{
    Vector4 first;
}

/// <summary>One vector per point light slot of the global UBO.</summary>
[InlineArray(10)]
struct PointShadowInfos
{
    Vector4 first;
}

/// <summary>The reflection probes a frame can blend.</summary>
[InlineArray(8)]
struct ReflectionProbes
{
    ReflectionProbeData first;
}

/// <summary>The irradiance volumes a frame can blend.</summary>
[InlineArray(4)]
struct IrradianceVolumes
{
    IrradianceVolumeData first;
}

/// <summary><c>ReflectionProbe</c> of lighting.slang.</summary>
[StructLayout(LayoutKind.Sequential)]
struct ReflectionProbeData
{
    public Vector4 Position;
    public Vector4 BoxMin;
    public Vector4 BoxMax;
}

/// <summary>Four integers, an <c>int4</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
record struct Int4(int X, int Y, int Z, int W);

/// <summary><c>IrradianceVolume</c> of lighting.slang.</summary>
[StructLayout(LayoutKind.Sequential)]
struct IrradianceVolumeData
{
    public Vector4 Origin;
    public Vector4 Spacing;
    public Int4 Counts;
    public Int4 BaseCell;
}

/// <summary>
/// <c>LightingUbo</c> of lighting.slang, which documents the fields. Every member is a multiple of 16 bytes, so the
/// sequential layout is the std140 one.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct LightingUbo
{
    /// <summary>The camera cascades and the capture one.</summary>
    public const int Cascades = 5;

    public Matrix4x4 ViewProjection;
    public Matrix4x4 InverseViewProjection;
    public Matrix4x4 PreviousViewProjection;
    public CascadeMatrices CascadeMatrices;
    public CascadeInfos CascadeInfo;
    public Vector4 DirectionalShadow;
    public PointShadowInfos PointShadows;
    public Vector4 CameraPosition;
    public Vector4 Viewport;
    public Vector4 Features;
    public Vector4 Environment;
    public Vector4 ShadowMaps;
    public ReflectionProbes Probes;
    public IrradianceVolumes Volumes;

    /// <summary>A block with every feature off: no light has a shadow and there is nothing to reflect.</summary>
    public static LightingUbo Disabled()
    {
        var ubo = default(LightingUbo);
        ubo.DirectionalShadow.X = -1f;
        for (var i = 0; i < 10; i++)
        {
            ubo.PointShadows[i].X = -1f;
        }

        ubo.ShadowMaps = new Vector4(1f, 1f, 0.05f, 0f);
        return ubo;
    }
}
