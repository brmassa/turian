namespace Turian.Engine.Core;

/// <summary>A body part of a humanoid set by hand in a model's import settings.</summary>
[PublicAPI]
public sealed class HumanoidBoneOverride
{
    /// <summary>Gets or sets the body part.</summary>
    public HumanoidBone Bone { get; set; }

    /// <summary>Gets or sets the name of the node playing it, or empty when the rig has no such part.</summary>
    public string Node { get; set; } = string.Empty;
}
