namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    readonly PropertyAnimationMixer properties = new();

    /// <summary>
    /// Adds a player's property tracks at its current time to this frame's, for an <see cref="Evaluate"/> override.
    /// Weights adding up to less than one leave the rest to each property's own value.
    /// </summary>
    /// <param name="player">The player, already advanced.</param>
    /// <param name="weight">The clip's share of the blend.</param>
    protected void AddProperties(AnimationClipPlayer player, float weight = 1)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.Properties is { } asset)
        {
            properties.Add(this, asset, player.Time, weight);
        }
    }

    internal PropertyAnimationAsset? LoadProperties(AnimationSetEntry? entry)
    {
        if (entry is null || !entry.HasProperties)
        {
            return null;
        }

        if (entry.PropertiesInstance is { } instance)
        {
            return instance;
        }

        var id = entry.Properties!.AssetId;
        var loaded = AssetLoader?.LoadContentAsync<PropertyAnimationAsset>(id).GetAwaiter().GetResult();
        if (loaded is null)
        {
            Report(id, "property animation");
        }

        return loaded;
    }

    // The clip of an entry that only animates properties: no tracks, the properties' length.
    AnimationClipAsset? PropertyClip(AnimationSetEntry? entry) =>
        entry is { HasClip: false } && LoadProperties(entry) is { } asset
            ? new AnimationClipAsset { Duration = asset.Duration }
            : null;

    /// <summary>Gets the scene node of a body part, or <c>null</c> when the character has none or has not started.</summary>
    /// <param name="bone">The body part.</param>
    public Node? GetBone(HumanoidBone bone)
    {
        var index = skeleton is { } bones && (int)bone < bones.Humanoid.Count ? bones.Humanoid[(int)bone] : -1;
        return index < 0 ? null : bound[index];
    }

    internal Node? TargetNode(PropertyTrack track)
    {
        if (track.Bone is { } bone)
        {
            return GetBone(bone);
        }

        var slot = track.Slot?.AssetId ?? Guid.Empty;
        return slot == Guid.Empty || Node is null ? Node : FindSlot(Node, slot);
    }

    static Node? FindSlot(Node node, Guid slot)
    {
        foreach (var component in node.Components)
        {
            if (component is AnimationSlotComponent { Slot: { } asset } && asset.Id == slot)
            {
                return node;
            }
        }

        foreach (var child in node.Children)
        {
            if (FindSlot(child, slot) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    internal string NameOf(DataAsset asset) =>
        Assets is { } assets && assets.TryGetAsset(asset.Id, out var record) && record is not null
            ? record.SourceRelativePath
            : asset.Id.ToString();
}

public sealed partial class AnimationClipPlayer
{
    PropertyAnimationAsset? propertyAnimation;
    bool propertiesLoaded;

    // Resolved on first use, so a player made again after a reimport finds it too.
    internal PropertyAnimationAsset? Properties
    {
        get
        {
            if (!propertiesLoaded)
            {
                propertiesLoaded = true;
                propertyAnimation = owner.LoadProperties(Entry);
            }

            return propertyAnimation;
        }
    }
}
