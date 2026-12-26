namespace Turian.Engine.Core;

/// <summary>Captures the surroundings from the node so that surfaces inside its box reflect them.</summary>
[DisallowMultipleComponent]
[ComponentContextMenu("Rendering/Reflection Probe")]
[TypeId("7f3b9a62-2d0e-4c57-9b1a-5e84c3d6f20a")]
public class ReflectionProbeComponent : BoxVolumeComponent
{
    /// <summary>Gets or sets the strength of the reflections.</summary>
    public float Intensity
    {
        get;
        set => field = float.IsFinite(value) && value > 0f ? value : 0f;
    } = 1f;

    /// <summary>Gets or sets when the probe captures.</summary>
    public ProbeUpdateMode UpdateMode { get; set; } = ProbeUpdateMode.OnLoad;

    /// <summary>Gets a counter that changes each time a new capture is requested. It is not saved.</summary>
    [JsonIgnore]
    [Hide]
    public int CaptureVersion { get; private set; }

    /// <summary>Requests a new capture.</summary>
    public void Refresh() => CaptureVersion++;
}
