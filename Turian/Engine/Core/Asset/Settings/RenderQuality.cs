namespace Turian.Engine.Core;

/// <summary>How much GPU time a lighting feature may spend; <see cref="Off"/> skips it.</summary>
public enum RenderQuality
{
    /// <summary>The feature does not run.</summary>
    Off,

    /// <summary>The cheapest form, for weak or mobile GPUs.</summary>
    Low,

    /// <summary>The balanced form.</summary>
    Medium,

    /// <summary>The best looking form.</summary>
    High,
}
