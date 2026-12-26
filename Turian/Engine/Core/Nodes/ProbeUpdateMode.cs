namespace Turian.Engine.Core;

/// <summary>When a reflection probe captures its surroundings.</summary>
public enum ProbeUpdateMode
{
    /// <summary>Once when the scene loads, and again on request.</summary>
    OnLoad,

    /// <summary>Continuously, for surroundings that change.</summary>
    Realtime,
}
