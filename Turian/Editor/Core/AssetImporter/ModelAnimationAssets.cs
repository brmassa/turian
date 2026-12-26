namespace Turian.Editor.Core;

/// <summary>Builds the skeleton, skin and clip child assets every model importer produces the same way.</summary>
static partial class ModelAnimationAssets
{
    static readonly ConcurrentDictionary<string, bool> reportedNodes = new(StringComparer.Ordinal);

    /// <summary>Gets whether the model's meta file allows importing clips; a model without one imports them.</summary>
    public static bool ImportsAnimations(string filePath) => Settings(filePath).ImportAnimations;

    /// <summary>Builds the skeleton child from nodes listed parent first.</summary>
    public static SkeletonAsset Skeleton(
        Guid parentAssetId, string filePath, List<string> names, List<int> parents, List<Transform> rest)
    {
        var settings = Settings(filePath);
        foreach (var node in settings.BoneMap.Select(static item => item.Node))
        {
            if (!string.IsNullOrEmpty(node) && !names.Contains(node)
                && reportedNodes.TryAdd($"{filePath}|{node}", true))
            {
                Log.Logger.LogWarning("{Model} has no node {Node} set in its bone map", Path.GetFileName(filePath), node);
            }
        }

        return new SkeletonAsset
        {
            Id = AssetIdFactory.Derive(parentAssetId, "skeleton"),
            RelativePath = $"{Path.GetFileName(filePath)}#skeleton",
            Names = names,
            Parents = parents,
            Rest = rest,
            Humanoid = HumanoidMapper.Detect(names, parents, settings.BoneMap),
            ReferencePose = settings.ReferencePose,
        };
    }

    // The settings of the model's meta file; a model without one has the defaults.
    static ModelImportSettings Settings(string filePath)
    {
        var meta = $"{filePath}.meta";
        return File.Exists(meta) && Asset.Load(meta) is ModelImportAsset model ? model.ImportSettings : new();
    }

    /// <summary>Builds a skin child; <see cref="SkinAsset.JointBounds"/> starts as given.</summary>
    public static SkinAsset Skin(
        Guid parentAssetId, string filePath, int index, List<int> joints, List<Matrix4x4> inverseBinds,
        List<Bounds> jointBounds) => new()
        {
            Id = SkinId(parentAssetId, index),
            RelativePath = $"{Path.GetFileName(filePath)}#skin:{index}",
            Skeleton = new AssetReference<SkeletonAsset>(AssetIdFactory.Derive(parentAssetId, "skeleton")),
            Joints = joints,
            InverseBinds = inverseBinds,
            JointBounds = jointBounds,
        };

    public static Guid SkinId(Guid parentAssetId, int index) => AssetIdFactory.Derive(parentAssetId, $"skin:{index}");

    /// <summary>Gets a clip name that is not in <paramref name="taken"/> yet, and adds it.</summary>
    public static string UniqueName(string name, int index, HashSet<string> taken)
    {
        var root = string.IsNullOrEmpty(name) ? $"Animation {index}" : name;
        var unique = root;
        for (var n = 2; !taken.Add(unique); n++)
        {
            unique = $"{root} ({n})";
        }

        return unique;
    }

    /// <summary>Makes morph target names unique, naming the unnamed by their position.</summary>
    public static List<string> TargetNames(int count, Func<int, string?> name)
    {
        HashSet<string> taken = [];
        List<string> names = new(count);
        for (var i = 0; i < count; i++)
        {
            names.Add(UniqueName(name(i) is { Length: > 0 } given ? given : $"Target {i}", i, taken));
        }

        return names;
    }

    /// <summary>Gets the stored form of a clip child.</summary>
    public static byte[] Bytes(AnimationClipAsset clip)
    {
        using var stream = new MemoryStream();
        clip.Write(stream);
        return stream.ToArray();
    }

    /// <summary>Adds a component whose id survives reimports, so overrides scenes store against it keep matching.</summary>
    public static T AddComponent<T>(Node node, string role)
        where T : Component, new()
    {
        var component = node.AddComponent<T>();
        component.Id = AssetIdFactory.Derive(node.Id, role);
        return component;
    }

    /// <summary>
    /// Adds the animator to a prefab root. It plays the first clip long enough to show motion, so a one-frame
    /// targeting pose is not the default.
    /// </summary>
    public static void AddAnimator(Node root, Guid parentAssetId, IReadOnlyList<AnimationClipAsset> clips)
    {
        var animator = AddComponent<AnimatorComponent>(root, "animator");
        animator.Skeleton = new AssetReference<SkeletonAsset>(AssetIdFactory.Derive(parentAssetId, "skeleton"));
        if ((clips.FirstOrDefault(static c => c.Duration > 0.1f) ?? clips.FirstOrDefault()) is { } clip)
        {
            animator.Clip = new AssetReference<AnimationClipAsset>(clip.Id);
        }
    }
}
