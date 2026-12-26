namespace Turian.Engine.Core;

/// <summary>The pixels along a side of a light's shadow maps.</summary>
public enum ShadowResolution
{
    /// <summary>The size the project's shadow quality picks.</summary>
    Automatic,

    /// <summary>512 pixels.</summary>
    Low = 512,

    /// <summary>1024 pixels.</summary>
    Medium = 1024,

    /// <summary>2048 pixels.</summary>
    High = 2048,

    /// <summary>4096 pixels.</summary>
    VeryHigh = 4096,
}
