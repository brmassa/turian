namespace Turian.Editor.Core;

public partial class GltfModelImporter
{
    /// <inheritdoc/>
    /// <remarks>Only the model's prefab child has content: the node tree of the default scene.</remarks>
    public string? CreateChildAssetContent(Guid parentAssetId, Asset child, string filePath)
    {
        if (child is not Prefab)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(ReadJson(filePath));
        if (BuildHierarchy(parentAssetId, filePath, doc.RootElement) is not { } hierarchy)
        {
            return null;
        }

        if (hierarchy.Skeleton is not null)
        {
            ModelAnimationAssets.AddAnimator(
                hierarchy.Root, parentAssetId, Clips(parentAssetId, filePath, doc.RootElement, hierarchy));
        }

        return Serializer.Serialize(hierarchy.Root);
    }

    static string ReadJson(string filePath) =>
        Path.GetExtension(filePath).Equals(".glb", StringComparison.OrdinalIgnoreCase)
            ? ModelUtils.LoadJsonFromGlb(filePath)
            : File.ReadAllText(filePath);

    static IEnumerable<Asset> HierarchyAssets(Guid parentAssetId, string filePath, JsonElement root)
    {
        if (BuildHierarchy(parentAssetId, filePath, root) is not { } hierarchy)
        {
            yield break;
        }

        foreach (var mesh in hierarchy.Meshes)
        {
            yield return mesh;
        }

        foreach (var asset in AnimationAssets(parentAssetId, filePath, root, hierarchy))
        {
            yield return asset;
        }

        yield return new Prefab
        {
            Id = AssetIdFactory.Derive(parentAssetId, "prefab"),
            RelativePath = $"{Path.GetFileName(filePath)}#prefab",
        };
    }

    /// <summary>Walks the default scene like <see cref="GltfModelReader"/>, or returns null when the file has no scene graph.</summary>
    static Hierarchy? BuildHierarchy(Guid parentAssetId, string filePath, JsonElement root)
    {
        var hasMeshes = TryGetItems(root, "meshes", out var meshes);
        var animated = TryGetItems(root, "animations", out _);
        if ((!hasMeshes && !animated) || SceneRoots(root) is not { } roots
            || !root.TryGetProperty("nodes", out var nodes))
        {
            return null;
        }

        var walker = new HierarchyWalker(parentAssetId, filePath, root, meshes, nodes);
        // The file's own root scale stays on a child, so resetting the placed model's transform never resizes it.
        var container = walker.CreateNode(Path.GetFileNameWithoutExtension(filePath), new Transform());
        foreach (var sceneRoot in roots.EnumerateArray())
        {
            walker.Visit(sceneRoot.GetInt32(), -1).Parent = container;
        }

        var usedSkins = walker.AddSkinnedComponents(container);
        var skeleton = animated || usedSkins.Count > 0
            ? ModelAnimationAssets.Skeleton(parentAssetId, filePath, walker.Names, walker.Parents, walker.Rest)
            : null;
        return new Hierarchy(walker.Meshes, container, skeleton, walker.NodeIndices, usedSkins);
    }

    // The default scene's root nodes, or null when there are none.
    static JsonElement? SceneRoots(JsonElement root)
    {
        if (!TryGetItems(root, "scenes", out var scenes) || !root.TryGetProperty("nodes", out _))
        {
            return null;
        }

        // Validates node and mesh indices and cycles, so the walk cannot fail or recurse forever.
        GltfModelReader.GetMeshOrder(root);
        var scene = scenes[root.TryGetProperty("scene", out var index) ? index.GetInt32() : 0];
        return TryGetItems(scene, "nodes", out var roots) ? roots : null;
    }

    static bool TryGetItems(JsonElement element, string name, out JsonElement items) =>
        element.TryGetProperty(name, out items) && items.GetArrayLength() > 0;

    sealed record Hierarchy(
        List<MeshAsset> Meshes,
        Node Root,
        SkeletonAsset? Skeleton,
        Dictionary<int, int> NodeIndices,
        SortedDictionary<int, List<MeshAsset>> UsedSkins);

    sealed class HierarchyWalker(Guid parentAssetId, string filePath, JsonElement root, JsonElement meshes,
        JsonElement nodes)
    {
        int nodeCounter;
        uint subMeshCursor;

        readonly List<(Node Node, MeshAsset Mesh, int Skin)> skinned = [];

        public List<MeshAsset> Meshes { get; } = [];

        public List<string> Names { get; } = [];

        public List<int> Parents { get; } = [];

        public List<Transform> Rest { get; } = [];

        /// <summary>Skeleton index of each visited glTF node.</summary>
        public Dictionary<int, int> NodeIndices { get; } = [];

        public Node CreateNode(string name, Transform transform) => new()
        {
            Id = AssetIdFactory.Derive(parentAssetId, $"node:{nodeCounter++}"),
            Name = name,
            Transform = transform,
        };

        public Node Visit(int index, int parent)
        {
            var source = nodes[index];
            var name = source.TryGetProperty("name", out var value) ? value.GetString() : null;
            var node = CreateNode(string.IsNullOrEmpty(name) ? "Node" : name, LocalTransform(source));
            var self = Names.Count;
            if (!NodeIndices.TryAdd(index, self))
            {
                throw new InvalidDataException("glTF scene visits a node twice.");
            }

            Names.Add(node.Name);
            Parents.Add(parent);
            Rest.Add(node.Transform);
            AttachMesh(node, source);
            if (source.TryGetProperty("children", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    Visit(child.GetInt32(), self).Parent = node;
                }
            }

            return node;
        }

        // A skinned mesh waits until every joint is known.
        void AttachMesh(Node node, JsonElement source)
        {
            if (!source.TryGetProperty("mesh", out var mesh) || AddMesh(mesh.GetInt32()) is not { } asset)
            {
                return;
            }

            AddMorphTargets(asset, source, meshes[mesh.GetInt32()]);
            if (source.TryGetProperty("skin", out var skin) && HasJoints(mesh.GetInt32()))
            {
                skinned.Add((node, asset, skin.GetInt32()));
            }
            else
            {
                AddUnskinned(node, asset);
            }
        }

        /// <summary>
        /// Gives every skinned mesh node its component once all joints are known, and returns the meshes of each
        /// skin whose joints are all in the scene.
        /// </summary>
        public SortedDictionary<int, List<MeshAsset>> AddSkinnedComponents(Node container)
        {
            SortedDictionary<int, List<MeshAsset>> used = [];
            foreach (var (node, mesh, skin) in skinned)
            {
                var joints = root.GetProperty("skins")[skin].GetProperty("joints");
                if (!joints.EnumerateArray().All(joint => NodeIndices.ContainsKey(joint.GetInt32())))
                {
                    AddUnskinned(node, mesh);
                    continue;
                }

                var component = ModelAnimationAssets.AddComponent<SkinnedModelComponent>(node, "model");
                component.Mesh = new AssetReference<MeshAsset>(mesh.Id);
                component.Skin = new AssetReference<SkinAsset>(ModelAnimationAssets.SkinId(parentAssetId, skin));
                component.SkeletonRoot = container;
                component.MorphWeights = [.. mesh.MorphTargetWeights];
                if (!used.TryGetValue(skin, out var meshList))
                {
                    used[skin] = meshList = [];
                }

                meshList.Add(mesh);
            }

            return used;
        }

        static void AddUnskinned(Node node, MeshAsset mesh)
        {
            var reference = new AssetReference<MeshAsset>(mesh.Id);
            if (mesh.MorphTargetNames.Count == 0)
            {
                ModelAnimationAssets.AddComponent<ModelComponent>(node, "model").Mesh = reference;
                return;
            }

            var component = ModelAnimationAssets.AddComponent<SkinnedModelComponent>(node, "model");
            component.Mesh = reference;
            component.MorphWeights = [.. mesh.MorphTargetWeights];
        }

        static void AddMorphTargets(MeshAsset asset, JsonElement node, JsonElement mesh)
        {
            var count = TargetCount(mesh);
            if (count == 0)
            {
                return;
            }

            asset.MorphTargetNames = TargetNames(mesh, count);
            // A node's weights override its mesh's.
            var weights = node.TryGetProperty("weights", out var own) || mesh.TryGetProperty("weights", out own)
                ? own.EnumerateArray().Select(static w => w.GetSingle()).ToArray()
                : [];
            asset.MorphTargetWeights = [.. Enumerable.Range(0, count).Select(i => i < weights.Length ? weights[i] : 0)];
        }

        bool HasJoints(int meshIndex) => meshes[meshIndex].GetProperty("primitives").EnumerateArray()
            .Any(static primitive => primitive.GetProperty("attributes").TryGetProperty("JOINTS_0", out _));

        MeshAsset? AddMesh(int meshIndex)
        {
            var count = 0u;
            var bounds = Bounds.Empty;
            foreach (var primitive in meshes[meshIndex].GetProperty("primitives").EnumerateArray())
            {
                var position = Accessor(primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32());
                var indices = primitive.TryGetProperty("indices", out var accessor) ? Accessor(accessor.GetInt32()) : position;
                // The reader builds no submesh for a primitive without indices.
                if (indices.GetProperty("count").GetInt32() == 0)
                {
                    continue;
                }

                count++;
                bounds = bounds.Encapsulate(PositionBounds(position));
            }

            if (count == 0)
            {
                return null;
            }

            var mesh = new MeshAsset
            {
                Id = AssetIdFactory.Derive(parentAssetId, $"mesh:{Meshes.Count}"),
                RelativePath = $"{Path.GetFileName(filePath)}#mesh:{Meshes.Count}",
                Model = new AssetReference<ModelAsset>(parentAssetId),
                SubMeshStart = subMeshCursor,
                SubMeshCount = count,
                Bounds = bounds,
            };
            subMeshCursor += count;
            Meshes.Add(mesh);
            return mesh;
        }

        JsonElement Accessor(int index) => root.GetProperty("accessors")[index];
    }

    static int TargetCount(JsonElement mesh) =>
        mesh.GetProperty("primitives")[0].TryGetProperty("targets", out var targets) ? targets.GetArrayLength() : 0;

    static List<string> TargetNames(JsonElement mesh, int count)
    {
        var names = mesh.TryGetProperty("extras", out var extras) && extras.ValueKind == JsonValueKind.Object
            && extras.TryGetProperty("targetNames", out var given) && given.ValueKind == JsonValueKind.Array
                ? given
                : default;
        return ModelAnimationAssets.TargetNames(count, i =>
            names.ValueKind == JsonValueKind.Array && i < names.GetArrayLength()
                && names[i].ValueKind == JsonValueKind.String
                    ? names[i].GetString()
                    : null);
    }

    static Bounds PositionBounds(JsonElement accessor) =>
        accessor.TryGetProperty("min", out var min) && accessor.TryGetProperty("max", out var max)
            ? new Bounds(Vector3Of(min), Vector3Of(max))
            : Bounds.Empty;

    static Vector3 Vector3Of(JsonElement array) =>
        new(array[0].GetSingle(), array[1].GetSingle(), array[2].GetSingle());

    static Transform LocalTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var matrix) && matrix.GetArrayLength() == 16)
        {
            return FromMatrix(MemoryMarshal.Cast<float, Matrix4x4>(
                matrix.EnumerateArray().Select(static value => value.GetSingle()).ToArray())[0]);
        }

        return new Transform
        {
            Position = node.TryGetProperty("translation", out var translation) ? Vector3Of(translation) : Vector3.Zero,
            Orientation = node.TryGetProperty("rotation", out var rotation)
                ? new Quaternion(rotation[0].GetSingle(), rotation[1].GetSingle(), rotation[2].GetSingle(),
                    rotation[3].GetSingle())
                : Quaternion.Identity,
            Scale = node.TryGetProperty("scale", out var scale) ? Vector3Of(scale) : Vector3.One,
        };
    }

    static Transform FromMatrix(Matrix4x4 matrix) =>
        Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation)
            ? new Transform { Position = translation, Orientation = rotation, Scale = scale }
            : new Transform { Position = matrix.Translation };
}
