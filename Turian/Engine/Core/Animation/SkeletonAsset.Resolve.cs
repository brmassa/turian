namespace Turian.Engine.Core;

public partial class SkeletonAsset
{
    /// <summary>
    /// Reads the skeleton registered under <paramref name="assetId"/>. The instance is shared between callers and
    /// must not be changed.
    /// </summary>
    /// <param name="database">The asset database the skeleton is registered in.</param>
    /// <param name="assetId">Identifier of the skeleton child asset.</param>
    /// <returns>The skeleton, or <c>null</c> when it cannot be resolved or is inconsistent.</returns>
    public static SkeletonAsset? Resolve(AssetDatabase database, Guid assetId)
    {
        ArgumentNullException.ThrowIfNull(database);
        return AnimationAssetCache.Of(database).Resolve(database, assetId, stream =>
        {
            var skeleton = Read(stream);
            skeleton?.ApplyReferencePose(database, assetId);
            return skeleton;
        });
    }

    static SkeletonAsset? Read(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var skeleton = Serializer.LoadData<SkeletonAsset>(reader.ReadToEnd());
        skeleton?.Validate();
        return skeleton;
    }

    // The other skeleton is read for its own rest only, so references cannot chain or cycle.
    void ApplyReferencePose(AssetDatabase database, Guid assetId)
    {
        if (ReferencePose is not { AssetId: var id } || id == Guid.Empty || id == assetId)
        {
            return;
        }

        try
        {
            if (database.TryGetAssetProvider(id, out var provider) && provider is not null)
            {
                using var stream = provider.GetAssetStream();
                if (Read(stream) is { } reference)
                {
                    PoseRest = AnimationRetargeter.ReferenceRest(this, reference);
                    return;
                }
            }

            Log.Logger.LogWarning("The reference pose {Reference} of skeleton {AssetId} is missing", id, assetId);
        }
        catch (Exception ex)
        {
            Log.Logger.LogWarning(ex, "Failed to read the reference pose {Reference} of skeleton {AssetId}", id, assetId);
        }
    }

    void Validate()
    {
        if (!HasOrderedParents() || !HasKnownHumanoidNodes())
        {
            throw new InvalidDataException("The skeleton's node lists are inconsistent.");
        }
    }

    bool HasOrderedParents()
    {
        var count = Names.Count;
        var valid = Parents.Count == count && Rest.Count == count;
        for (var i = 0; valid && i < count; i++)
        {
            valid = Parents[i] >= -1 && Parents[i] < i;
        }

        return valid;
    }

    bool HasKnownHumanoidNodes()
    {
        foreach (var node in Humanoid)
        {
            if (node < -1 || node >= Names.Count)
            {
                return false;
            }
        }

        return true;
    }
}
