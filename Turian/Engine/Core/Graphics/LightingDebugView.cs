namespace Turian.Engine.Core;

/// <summary>A lighting term to show instead of the lit result; values match <c>features.z</c> of lighting.slang.</summary>
public enum LightingDebugView
{
    /// <summary>The lit result.</summary>
    None,

    /// <summary>The lit result tinted by the shadow cascade that covers it.</summary>
    Cascades,

    /// <summary>Ambient occlusion.</summary>
    AmbientOcclusion,

    /// <summary>Screen-space reflections.</summary>
    Reflections,

    /// <summary>Indirect diffuse light.</summary>
    Irradiance,

    /// <summary>World-space normals.</summary>
    Normals,
}
