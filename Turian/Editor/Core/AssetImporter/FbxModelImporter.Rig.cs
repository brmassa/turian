namespace Turian.Editor.Core;

public sealed partial class FbxModelImporter
{
    const float influenceThreshold = 0.01f;
    const string pivotMarker = "$AssimpFbx$";

    // Rigged files load again without pivot helper nodes, so their joints and hierarchy are the authored ones.
    static unsafe AssimpScene* Load(AssimpApi api, string filePath)
    {
        var scene = api.ImportFile(filePath, AssimpModelConverter.PostProcessFlags);
        if (scene is null || !IsRigged(scene) || !HasPivots(scene->MRootNode))
        {
            return scene;
        }

        api.ReleaseImport(scene);
        var properties = api.CreatePropertyStore();
        try
        {
            api.SetImportPropertyInteger(properties, "IMPORT_FBX_PRESERVE_PIVOTS", 0);
            return api.ImportFileExWithProperties(filePath, AssimpModelConverter.PostProcessFlags, null, properties);
        }
        finally
        {
            api.ReleasePropertyStore(properties);
        }
    }

    static unsafe bool IsRigged(AssimpScene* scene)
    {
        for (uint i = 0; i < scene->MNumMeshes; i++)
        {
            if (scene->MMeshes[i]->MNumBones > 0)
            {
                return true;
            }
        }

        for (uint i = 0; i < scene->MNumAnimations; i++)
        {
            if (scene->MAnimations[i]->MNumChannels > 0 || scene->MAnimations[i]->MNumMorphMeshChannels > 0)
            {
                return true;
            }
        }

        return false;
    }

    static unsafe bool HasPivots(AssimpNode* node)
    {
        if (node->MName.AsString.Contains(pivotMarker, StringComparison.Ordinal))
        {
            return true;
        }

        for (uint i = 0; i < node->MNumChildren; i++)
        {
            if (HasPivots(node->MChildren[i]))
            {
                return true;
            }
        }

        return false;
    }

    static unsafe FbxRig BuildRig(AssimpScene* scene, FbxNodeInfo root, List<FbxMeshInfo> meshes)
    {
        var rig = new FbxRig([], [], [], [], [], []);
        Dictionary<string, int> nodes = new(StringComparer.Ordinal);
        foreach (var child in root.Children)
        {
            Flatten(child, -1, rig, nodes);
        }

        BuildSkins(scene, meshes, rig, nodes);
        BuildClips(scene, rig, nodes, MorphNames(root, meshes));
        return rig;
    }

    // The shapes of each mesh node by name, in the order this load's keys index them; the first node of a name wins,
    // as in the skeleton.
    static Dictionary<string, IReadOnlyList<string>> MorphNames(FbxNodeInfo root, List<FbxMeshInfo> meshes)
    {
        Dictionary<string, IReadOnlyList<string>> targets = new(StringComparer.Ordinal);
        Stack<FbxNodeInfo> open = new([root]);
        while (open.TryPop(out var node))
        {
            if (node.MeshIndex >= 0 && meshes[node.MeshIndex].MorphTargets.Count > 0)
            {
                targets.TryAdd(node.Name, meshes[node.MeshIndex].Shapes);
            }

            foreach (var child in node.Children)
            {
                open.Push(child);
            }
        }

        return targets;
    }

    static void Flatten(FbxNodeInfo source, int parent, FbxRig rig, Dictionary<string, int> nodes)
    {
        var self = rig.Names.Count;
        nodes.TryAdd(source.Name, self);
        rig.Names.Add(source.Name);
        rig.Parents.Add(parent);
        rig.Rest.Add(new Transform
        {
            Position = source.Position,
            Orientation = source.Orientation,
            Scale = source.Scale,
        });
        foreach (var child in source.Children)
        {
            Flatten(child, self, rig, nodes);
        }
    }

    // The glTF exporter writes one skin for the whole file, its joints in the order the meshes first name their
    // bones, so vertex joint indices follow that order. Each mesh still has its own inverse binds.
    static unsafe void BuildSkins(
        AssimpScene* scene, List<FbxMeshInfo> meshes, FbxRig rig, Dictionary<string, int> nodes)
    {
        var (joints, anyBind) = Joints(scene);
        if (joints.Count == 0 || !joints.TrueForAll(nodes.ContainsKey))
        {
            return;
        }

        SkinMeshes(scene, meshes, rig, nodes, joints, anyBind);
    }

    static unsafe void SkinMeshes(AssimpScene* scene, List<FbxMeshInfo> meshes, FbxRig rig,
        Dictionary<string, int> nodes, List<string> joints, Dictionary<string, Matrix4x4> anyBind)
    {
        var indices = joints.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.Ordinal);
        for (var i = 0; i < meshes.Count; i++)
        {
            var binds = joints.Select(name => anyBind[name]).ToList();
            var bounds = Enumerable.Repeat(Bounds.Empty, joints.Count).ToList();
            if (BindMesh(scene, meshes[i], indices, binds, bounds))
            {
                rig.MeshSkins[i] = ShareSkin(rig, [.. joints.Select(name => nodes[name])], binds, bounds);
            }
        }
    }

    // Takes the mesh's own inverse binds and joint bounds; false when none of its parts has a bone.
    static unsafe bool BindMesh(AssimpScene* scene, FbxMeshInfo mesh, Dictionary<string, int> indices,
        List<Matrix4x4> binds, List<Bounds> bounds)
    {
        HashSet<int> bound = [];
        foreach (var sceneMesh in mesh.SceneMeshes)
        {
            AddBones(scene->MMeshes[sceneMesh], indices, binds, bounds, bound);
        }

        return bound.Count > 0;
    }

    // Every bone in the order the meshes first name it, with the first inverse bind seen for it.
    static unsafe (List<string> Joints, Dictionary<string, Matrix4x4> Binds) Joints(AssimpScene* scene)
    {
        List<string> joints = [];
        Dictionary<string, Matrix4x4> anyBind = new(StringComparer.Ordinal);
        for (uint m = 0; m < scene->MNumMeshes; m++)
        {
            var mesh = scene->MMeshes[m];
            for (uint b = 0; b < mesh->MNumBones; b++)
            {
                var bone = mesh->MBones[b];
                if (anyBind.TryAdd(bone->MName.AsString, Matrix4x4.Transpose(bone->MOffsetMatrix)))
                {
                    joints.Add(bone->MName.AsString);
                }
            }
        }

        return (joints, anyBind);
    }

    // Meshes with the same inverse binds share a skin, whose joint bounds grow to hold them all.
    static int ShareSkin(FbxRig rig, List<int> joints, List<Matrix4x4> binds, List<Bounds> bounds)
    {
        var skin = rig.Skins.FindIndex(s => s.InverseBinds.SequenceEqual(binds));
        if (skin < 0)
        {
            rig.Skins.Add(new FbxSkinInfo(joints, binds, bounds));
            return rig.Skins.Count - 1;
        }

        var shared = rig.Skins[skin].JointBounds;
        for (var j = 0; j < shared.Count; j++)
        {
            shared[j] = shared[j].Encapsulate(bounds[j]);
        }

        return skin;
    }

    static unsafe void AddBones(
        AssimpMesh* mesh, Dictionary<string, int> indices, List<Matrix4x4> binds, List<Bounds> bounds,
        HashSet<int> bound)
    {
        for (uint b = 0; b < mesh->MNumBones; b++)
        {
            var bone = mesh->MBones[b];
            var joint = indices[bone->MName.AsString];
            if (bound.Add(joint))
            {
                binds[joint] = Matrix4x4.Transpose(bone->MOffsetMatrix);
            }

            for (uint w = 0; w < bone->MNumWeights; w++)
            {
                if (bone->MWeights[w].MWeight > influenceThreshold)
                {
                    var vertex = mesh->MVertices[bone->MWeights[w].MVertexId];
                    bounds[joint] = bounds[joint].Encapsulate(Vector3.Transform(vertex, binds[joint]));
                }
            }
        }
    }

    static unsafe void BuildClips(AssimpScene* scene, FbxRig rig, Dictionary<string, int> nodes,
        Dictionary<string, IReadOnlyList<string>> morphs)
    {
        for (uint a = 0; a < scene->MNumAnimations; a++)
        {
            var animation = scene->MAnimations[a];
            var rate = animation->MTicksPerSecond > 0 ? animation->MTicksPerSecond : 25;
            List<ModelAnimationAssets.Channel> channels = [];
            for (uint c = 0; c < animation->MNumChannels; c++)
            {
                var source = animation->MChannels[c];
                if (!nodes.TryGetValue(source->MNodeName.AsString, out var node))
                {
                    continue;
                }

                channels.Add(Vectors(
                    node, AnimationTarget.Position, source->MPositionKeys, source->MNumPositionKeys, rate));
                channels.Add(Vectors(
                    node, AnimationTarget.Scale, source->MScalingKeys, source->MNumScalingKeys, rate));
                var times = new float[source->MNumRotationKeys];
                var values = new float[times.Length * 4];
                for (var k = 0; k < times.Length; k++)
                {
                    var key = source->MRotationKeys[k];
                    times[k] = (float)(key.MTime / rate);
                    values[k * 4] = key.MValue.X;
                    values[(k * 4) + 1] = key.MValue.Y;
                    values[(k * 4) + 2] = key.MValue.Z;
                    values[(k * 4) + 3] = key.MValue.W;
                }

                channels.Add(new(node, AnimationTarget.Orientation, AnimationInterpolation.Linear, times, values));
            }

            var weights = WeightChannels(animation, nodes, morphs, rate);
            if (channels.Count > 0 || weights.Count > 0)
            {
                rig.Clips.Add((animation->MName.AsString, channels, weights));
            }
        }
    }

    // A key lists only the targets keyed at its time. Assimp names a channel after its node, then "*" and a number,
    // and already gives weights from zero to one.
    static unsafe List<ModelAnimationAssets.WeightChannel> WeightChannels(Silk.NET.Assimp.Animation* animation,
        Dictionary<string, int> nodes, Dictionary<string, IReadOnlyList<string>> morphs, double rate)
    {
        List<ModelAnimationAssets.WeightChannel> result = [];
        for (uint c = 0; c < animation->MNumMorphMeshChannels; c++)
        {
            var source = animation->MMorphMeshChannels[c];
            var name = source->MName.AsString;
            var suffix = name.LastIndexOf('*');
            name = suffix < 0 ? name : name[..suffix];
            if (!nodes.TryGetValue(name, out var node) || !morphs.TryGetValue(name, out var targets))
            {
                continue;
            }

            var keys = targets.Select(static _ => (Times: new List<float>(), Values: new List<float>())).ToList();
            ReadWeightKeys(source, keys, rate);
            result.AddRange(keys.Select((track, i) => new ModelAnimationAssets.WeightChannel(
                node, targets[i], AnimationInterpolation.Linear, [.. track.Times], [.. track.Values])));
        }

        return result;
    }

    static unsafe void ReadWeightKeys(Silk.NET.Assimp.MeshMorphAnim* source, List<(List<float> Times, List<float> Values)> keys,
        double rate)
    {
        for (var k = 0; k < source->MNumKeys; k++)
        {
            var key = source->MKeys[k];
            for (var v = 0; v < key.MNumValuesAndWeights; v++)
            {
                if (key.MValues[v] < keys.Count)
                {
                    keys[(int)key.MValues[v]].Times.Add((float)(key.MTime / rate));
                    keys[(int)key.MValues[v]].Values.Add((float)key.MWeights[v]);
                }
            }
        }
    }

    static unsafe ModelAnimationAssets.Channel Vectors(
        int node, AnimationTarget target, Silk.NET.Assimp.VectorKey* keys, uint count, double rate)
    {
        var times = new float[count];
        var values = new float[count * 3];
        for (var k = 0; k < times.Length; k++)
        {
            times[k] = (float)(keys[k].MTime / rate);
            keys[k].MValue.CopyTo(values, k * 3);
        }

        return new(node, target, AnimationInterpolation.Linear, times, values);
    }

    static IEnumerable<Asset> AnimationAssets(Guid parentAssetId, string filePath, FbxImport import)
    {
        if (import.Rig is not { } rig)
        {
            yield break;
        }

        yield return SkeletonOf(parentAssetId, filePath, rig);

        for (var i = 0; i < rig.Skins.Count; i++)
        {
            var skin = rig.Skins[i];
            yield return ModelAnimationAssets.Skin(
                parentAssetId, filePath, i, skin.Joints, skin.InverseBinds, skin.JointBounds);
        }

        foreach (var clip in Clips(parentAssetId, filePath, import))
        {
            yield return clip;
        }
    }

    static SkeletonAsset SkeletonOf(Guid parentAssetId, string filePath, FbxRig rig) =>
        ModelAnimationAssets.Skeleton(parentAssetId, filePath, rig.Names, rig.Parents, rig.Rest);

    static List<AnimationClipAsset> Clips(Guid parentAssetId, string filePath, FbxImport import)
    {
        if (import.Rig is not { Clips.Count: > 0 } rig || !ModelAnimationAssets.ImportsAnimations(filePath))
        {
            return [];
        }

        var skeleton = SkeletonOf(parentAssetId, filePath, rig);
        HashSet<string> names = [];
        return [.. rig.Clips.Select((clip, i) => ModelAnimationAssets.Clip(
            parentAssetId, filePath, i, ModelAnimationAssets.UniqueName(clip.Name, i, names), skeleton,
            clip.Channels, clip.Weights))];
    }

    sealed record FbxRig(
        List<string> Names,
        List<int> Parents,
        List<Transform> Rest,
        List<FbxSkinInfo> Skins,
        Dictionary<int, int> MeshSkins,
        List<(string Name, List<ModelAnimationAssets.Channel> Channels,
            List<ModelAnimationAssets.WeightChannel> Weights)> Clips);

    sealed record FbxSkinInfo(List<int> Joints, List<Matrix4x4> InverseBinds, List<Bounds> JointBounds);
}
