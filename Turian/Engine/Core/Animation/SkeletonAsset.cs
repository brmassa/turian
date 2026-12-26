namespace Turian.Engine.Core;

/// <summary>
/// The node hierarchy of a model file in its rest pose, produced as a child asset by the model importers. Clips and
/// skins address its nodes by index, and it says which nodes play a human body part so clips can be retargeted.
/// </summary>
[TypeId("523a6d52-6f36-579b-bedd-72ede72b93f3")]
[PublicAPI]
public partial class SkeletonAsset : Asset
{
    /// <summary>Gets or sets the node names, ordered so that a parent always precedes its children.</summary>
    public List<string> Names { get; set; } = [];

    /// <summary>Gets or sets each node's parent index, or -1 for a node directly under the model's root.</summary>
    public List<int> Parents { get; set; } = [];

    /// <summary>Gets or sets each node's rest transform relative to its parent.</summary>
    public List<Transform> Rest { get; set; } = [];

    /// <summary>
    /// Gets or sets the node index of each <see cref="HumanoidBone"/>, or -1 where the rig has none. Empty when the
    /// skeleton is not a humanoid.
    /// </summary>
    public List<int> Humanoid { get; set; } = [];

    /// <summary>
    /// Gets or sets a skeleton of the same rig whose rest is the pose retargeting reads this one from, for a file
    /// that rests in a posed frame.
    /// </summary>
    public AssetReference<SkeletonAsset>? ReferencePose { get; set; }

    /// <summary>Gets the rest retargeting reads: <see cref="Rest"/>, or it turned into the reference pose.</summary>
    [JsonIgnore]
    internal IReadOnlyList<Transform> PoseRest
    {
        get => field ?? Rest;
        set;
    }

    /// <summary>Gets a value indicating whether the skeleton maps a human body, so it can exchange clips with other humanoids.</summary>
    [JsonIgnore]
    public bool IsHumanoid => Humanoid.Count > 0;
}
