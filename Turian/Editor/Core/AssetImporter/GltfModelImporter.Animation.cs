namespace Turian.Editor.Core;

public partial class GltfModelImporter
{
    const float influenceThreshold = 0.01f;

    /// <summary>Builds the skeleton, skin and clip children of a file that has skins or animations.</summary>
    static IEnumerable<Asset> AnimationAssets(
        Guid parentAssetId, string filePath, JsonElement root, Hierarchy hierarchy)
    {
        if (hierarchy.Skeleton is not { } skeleton)
        {
            yield break;
        }

        yield return skeleton;

        foreach (var skin in Skins(parentAssetId, filePath, root, hierarchy))
        {
            yield return skin;
        }

        foreach (var clip in Clips(parentAssetId, filePath, root, hierarchy))
        {
            yield return clip;
        }
    }

    static IEnumerable<SkinAsset> Skins(Guid parentAssetId, string filePath, JsonElement root, Hierarchy hierarchy)
    {
        if (hierarchy.UsedSkins.Count == 0)
        {
            yield break;
        }

        var data = new GltfData(filePath, root);
        var model = GltfModelReader.Load(filePath);
        foreach (var (index, meshes) in hierarchy.UsedSkins)
        {
            var skin = root.GetProperty("skins")[index];
            var joints = skin.GetProperty("joints").EnumerateArray()
                .Select(joint => hierarchy.NodeIndices[joint.GetInt32()]).ToList();
            var inverseBinds = Enumerable.Repeat(Matrix4x4.Identity, joints.Count).ToList();
            if (skin.TryGetProperty("inverseBindMatrices", out var accessor))
            {
                var values = data.Floats(accessor.GetInt32());
                MemoryMarshal.Cast<float, Matrix4x4>(values.AsSpan())[..joints.Count]
                    .CopyTo(CollectionsMarshal.AsSpan(inverseBinds));
            }

            yield return ModelAnimationAssets.Skin(
                parentAssetId, filePath, index, joints, inverseBinds, JointBounds(model, meshes, inverseBinds));
        }
    }

    static List<Bounds> JointBounds(ModelBuilder model, List<MeshAsset> meshes, List<Matrix4x4> inverseBinds)
    {
        var bounds = Enumerable.Repeat(Bounds.Empty, inverseBinds.Count).ToList();
        if (model.SkinVertices.Length == 0)
        {
            return bounds;
        }

        foreach (var mesh in meshes)
        {
            for (var s = mesh.SubMeshStart; s < mesh.SubMeshStart + mesh.SubMeshCount; s++)
            {
                var subMesh = model.SubMeshes[(int)s];
                for (var i = subMesh.IndexStart; i < subMesh.IndexStart + subMesh.IndexCount; i++)
                {
                    var vertex = (int)model.Indices[i];
                    var influences = model.SkinVertices[vertex];
                    for (var k = 0; k < 4; k++)
                    {
                        var joint = (int)((influences.Joints >> (16 * k)) & 0xFFFF);
                        if (influences.Weights[k] > influenceThreshold && joint < bounds.Count)
                        {
                            bounds[joint] = bounds[joint].Encapsulate(
                                Vector3.Transform(model.Vertices[vertex].Position, inverseBinds[joint]));
                        }
                    }
                }
            }
        }

        return bounds;
    }

    static List<AnimationClipAsset> Clips(Guid parentAssetId, string filePath, JsonElement root, Hierarchy hierarchy)
    {
        List<AnimationClipAsset> clips = [];
        if (hierarchy.Skeleton is not { } skeleton || !root.TryGetProperty("animations", out var animations)
            || !ModelAnimationAssets.ImportsAnimations(filePath))
        {
            return clips;
        }

        var data = new GltfData(filePath, root);
        HashSet<string> names = [];
        var index = 0;
        foreach (var animation in animations.EnumerateArray())
        {
            List<ModelAnimationAssets.Channel> channels = [];
            List<ModelAnimationAssets.WeightChannel> weights = [];
            var samplers = animation.GetProperty("samplers");
            foreach (var channel in animation.GetProperty("channels").EnumerateArray())
            {
                ReadChannel(root, data, hierarchy, samplers, channel, channels, weights);
            }

            var name = animation.TryGetProperty("name", out var value) ? value.GetString() : null;
            clips.Add(ModelAnimationAssets.Clip(
                parentAssetId, filePath, index, ModelAnimationAssets.UniqueName(name ?? string.Empty, index, names),
                skeleton, channels, weights));
            index++;
        }

        return clips;
    }

    // Adds the channel's keys, unless it drives something the engine does not animate or a node outside the scene.
    static void ReadChannel(JsonElement root, GltfData data, Hierarchy hierarchy, JsonElement samplers,
        JsonElement channel, List<ModelAnimationAssets.Channel> channels,
        List<ModelAnimationAssets.WeightChannel> weights)
    {
        var target = channel.GetProperty("target");
        var path = target.GetProperty("path").GetString();
        var property = Animated(path);
        if ((property is null && path != "weights") || !target.TryGetProperty("node", out var node)
            || !hierarchy.NodeIndices.TryGetValue(node.GetInt32(), out var skeletonNode))
        {
            return;
        }

        var sampler = samplers[channel.GetProperty("sampler").GetInt32()];
        var how = Interpolation(sampler);
        var input = data.Floats(sampler.GetProperty("input").GetInt32());
        var output = data.Floats(sampler.GetProperty("output").GetInt32());
        if (property is { } animated)
        {
            channels.Add(new(skeletonNode, animated, how, input, output));
        }
        else
        {
            weights.AddRange(WeightChannels(root, node.GetInt32(), skeletonNode, how, input, output));
        }
    }

    static AnimationTarget? Animated(string? path) => path switch
    {
        "translation" => AnimationTarget.Position,
        "rotation" => AnimationTarget.Orientation,
        "scale" => AnimationTarget.Scale,
        _ => null,
    };

    static AnimationInterpolation Interpolation(JsonElement sampler) =>
        (sampler.TryGetProperty("interpolation", out var mode) ? mode.GetString() : null) switch
        {
            "STEP" => AnimationInterpolation.Step,
            "CUBICSPLINE" => AnimationInterpolation.CubicSpline,
            _ => AnimationInterpolation.Linear,
        };

    // The output holds every target's weight for each key; cubic keys hold all in-tangents, values, out-tangents.
    static IEnumerable<ModelAnimationAssets.WeightChannel> WeightChannels(JsonElement root, int node,
        int skeletonNode, AnimationInterpolation interpolation, float[] times, float[] values)
    {
        if (!root.GetProperty("nodes")[node].TryGetProperty("mesh", out var index))
        {
            yield break;
        }

        var mesh = root.GetProperty("meshes")[index.GetInt32()];
        var count = TargetCount(mesh);
        var parts = interpolation == AnimationInterpolation.CubicSpline ? 3 : 1;
        if (count == 0)
        {
            yield break;
        }

        if (values.Length != (long)times.Length * count * parts)
        {
            Log.Logger.LogWarning("Morph weight animation does not match the targets of node {Node}; skipped", node);
            yield break;
        }

        var names = TargetNames(mesh, count);
        for (var target = 0; target < count; target++)
        {
            yield return new(skeletonNode, names[target], interpolation, times,
                Interleaved(values, target, count, times.Length * parts));
        }
    }

    static float[] Interleaved(float[] values, int target, int count, int length)
    {
        var track = new float[length];
        for (var i = 0; i < track.Length; i++)
        {
            track[i] = values[(i * count) + target];
        }

        return track;
    }
}
