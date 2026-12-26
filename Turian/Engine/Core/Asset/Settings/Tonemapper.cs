namespace Turian.Engine.Core;

/// <summary>The curve that maps linear HDR scene colours to the display. The values are read by composite.slang.</summary>
public enum Tonemapper
{
    /// <summary>The Narkowicz fit of the ACES filmic curve.</summary>
    Aces,

    /// <summary>The AgX curve, which desaturates very bright colours.</summary>
    AgX,

    /// <summary>The Khronos PBR Neutral curve, which keeps material colours.</summary>
    Neutral,

    /// <summary>Reinhard's curve applied per channel.</summary>
    Reinhard,
}
