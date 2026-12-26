namespace Turian.Editor.Core;

/// <summary>
/// Imports FBX model assets through Assimp into glTF 2.0 geometry and
/// emits one <see cref="MeshAsset"/> per mesh-bearing node, one <see cref="MaterialAsset"/> per
/// material, and a <see cref="Prefab"/> mirroring the node hierarchy. Textures referenced by the
/// file are registered as assets in place and bound by their own ids.
/// </summary>
public sealed partial class FbxModelImporter : IAssetImporter
{
    readonly object syncRoot = new();
    string cacheKey = string.Empty;
    FbxImport? cached;

    /// <inheritdoc/>
    public int Version => 9;

    /// <inheritdoc/>
    public bool IsValid(string filePath) =>
        !string.IsNullOrWhiteSpace(filePath)
        && Path.GetExtension(filePath).Equals(".fbx", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public object? ImportSettingsFor(Asset asset) => (asset as ModelImportAsset)?.ImportSettings;

    /// <inheritdoc/>
    public Asset CreateAsset(string filePath) => new ModelImportAsset
    {
        RelativePath = filePath,
        ImportSettings = new ModelImportSettings { Format = "fbx" },
    };

    /// <inheritdoc/>
    public IReadOnlyList<string> ImportToCache(Asset asset, string sourcePath, string importDirectory)
    {
        var blobFileName = $"{IAssetImporter.PrimaryArtifactName}.glb";
        var import = ReadAndExport(sourcePath, Path.Combine(importDirectory, blobFileName));

        Log.Logger.LogInformation(
            "Imported FBX {Source}: {MeshCount} meshes, {SubMeshCount} submeshes, {MaterialCount} materials",
            ImportLogNames.Source(sourcePath, asset.Id, ImportLogNames.ProjectRootOf(importDirectory)),
            import.Meshes.Count,
            import.SubMeshCount,
            import.Materials.Count);
        LogBaseColorAlpha(import, sourcePath, asset.Id, importDirectory);

        return [blobFileName];
    }

    /// <summary>Logs each non-opaque alpha mode inferred from a base color texture, so transparency is traceable.</summary>
    static void LogBaseColorAlpha(FbxImport import, string sourcePath, Guid assetId, string importDirectory)
    {
        var projectRoot = ImportLogNames.ProjectRootOf(importDirectory);
        var source = ImportLogNames.Source(sourcePath, assetId, projectRoot);
        for (var i = 0; i < import.TexturePaths.Count; i++)
        {
            if (!import.Materials.Any(material => material.BaseColor == i))
            {
                continue;
            }

            var texturePath = TexturePathOf(sourcePath, import.TexturePaths[i]);
            var texture = ImportLogNames.Relative(texturePath, projectRoot);
            if (import.TextureAlpha[i] is { } mode)
            {
                if (mode != AlphaMode.Opaque)
                {
                    Log.Logger.LogInformation(
                        "Inferred {AlphaMode} alpha mode for {Source} from base color texture {Texture}",
                        mode,
                        source,
                        texture);
                }
            }
            else if (File.Exists(texturePath))
            {
                Log.Logger.LogWarning(
                    "Could not scan the alpha of base color texture {Texture} of {Source}; its materials import as Opaque",
                    texture,
                    source);
            }
        }
    }

    /// <summary>Finds a texture the file names by relative path: beside the file, else from each parent folder up to the project's.</summary>
    /// <returns>The texture's absolute path, or the one beside the file when none exists.</returns>
    static string TexturePathOf(string filePath, string texture)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(filePath));
        var beside = Path.GetFullPath(Path.Combine(folder ?? string.Empty, texture));
        // The file keeps its paths when it is moved into a subfolder, away from its textures.
        while (folder is not null)
        {
            var candidate = Path.GetFullPath(Path.Combine(folder, texture));
            if (File.Exists(candidate))
            {
                return candidate;
            }

            folder = SettingsService.IsValid(folder) ? null : Path.GetDirectoryName(folder);
        }

        return beside;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Textures are files of their own, so they are registered as assets in place and referenced by
    /// their own ids; only materials, meshes and the prefab are children of the model.
    /// </remarks>
    public IEnumerable<Asset> CreateChildAssets(Guid parentAssetId, string filePath, IAssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var import = Read(filePath);
        var textureIds = ResolveTextures(import, filePath, context);

        for (var i = 0; i < import.Materials.Count; i++)
        {
            yield return BuildMaterial(parentAssetId, filePath, import.Materials[i], i, textureIds, import.TextureAlpha);
        }

        for (var i = 0; i < import.Meshes.Count; i++)
        {
            var mesh = import.Meshes[i];
            yield return new MeshAsset
            {
                Id = AssetIdFactory.Derive(parentAssetId, $"mesh:{i}"),
                RelativePath = $"{Path.GetFileName(filePath)}#mesh:{i}",
                Model = new AssetReference<ModelAsset>(parentAssetId),
                SubMeshStart = mesh.SubMeshStart,
                SubMeshCount = mesh.SubMeshCount,
                Bounds = mesh.Bounds,
                MorphTargetNames = [.. mesh.MorphTargets],
                MorphTargetWeights = [.. new float[mesh.MorphTargets.Count]],
            };
        }

        foreach (var asset in AnimationAssets(parentAssetId, filePath, import))
        {
            yield return asset;
        }

        yield return new Prefab
        {
            Id = AssetIdFactory.Derive(parentAssetId, "prefab"),
            RelativePath = $"{Path.GetFileName(filePath)}#prefab",
        };
    }

    /// <inheritdoc/>
    public string? CreateChildAssetContent(Guid parentAssetId, Asset child, string filePath)
    {
        if (child is not Prefab)
        {
            return null;
        }

        var import = Read(filePath);
        var root = BuildPrefabRoot(parentAssetId, import, Path.GetFileNameWithoutExtension(filePath));
        if (import.Rig is not null)
        {
            ModelAnimationAssets.AddAnimator(root, parentAssetId, Clips(parentAssetId, filePath, import));
        }

        return Serializer.Serialize(root);
    }

    /// <inheritdoc/>
    public byte[]? CreateChildAssetBinaryContent(Guid parentAssetId, Asset child, string filePath) =>
        child is AnimationClipAsset clip ? ModelAnimationAssets.Bytes(clip) : null;

    /// <summary>
    /// Builds the node hierarchy the importer stores as the model's prefab child.
    /// </summary>
    /// <param name="parentAssetId">Id of the model asset the meshes belong to.</param>
    /// <param name="filePath">Absolute path of the FBX file.</param>
    public Node BuildPrefabRoot(Guid parentAssetId, string filePath) =>
        BuildPrefabRoot(parentAssetId, Read(filePath), Path.GetFileNameWithoutExtension(filePath));

    static Node BuildPrefabRoot(Guid parentAssetId, FbxImport import, string rootName)
    {
        var counter = 0;
        List<(Node Node, int Mesh)> meshNodes = [];
        var root = BuildPrefabNode(parentAssetId, import.Root, ref counter, meshNodes);
        root.Name = rootName;
        foreach (var (node, mesh) in meshNodes)
        {
            var meshReference = new AssetReference<MeshAsset>(AssetIdFactory.Derive(parentAssetId, $"mesh:{mesh}"));
            var skinned = import.Rig?.MeshSkins.ContainsKey(mesh) == true;
            var targets = import.Meshes[mesh].MorphTargets.Count;
            if (skinned || targets > 0)
            {
                var component = ModelAnimationAssets.AddComponent<SkinnedModelComponent>(node, "model");
                component.Mesh = meshReference;
                component.MorphWeights = [.. new float[targets]];
                if (skinned)
                {
                    component.Skin = new AssetReference<SkinAsset>(
                        ModelAnimationAssets.SkinId(parentAssetId, import.Rig!.MeshSkins[mesh]));
                    component.SkeletonRoot = root;
                }
            }
            else
            {
                ModelAnimationAssets.AddComponent<ModelComponent>(node, "model").Mesh = meshReference;
            }
        }

        return root;
    }

    static Node BuildPrefabNode(
        Guid parentAssetId, FbxNodeInfo source, ref int counter, List<(Node Node, int Mesh)> meshNodes)
    {
        var node = new Node
        {
            Id = AssetIdFactory.Derive(parentAssetId, $"node:{counter++}"),
            Name = source.Name,
            Transform = new Transform
            {
                Position = source.Position,
                Orientation = source.Orientation,
                Scale = source.Scale,
            },
        };

        if (source.MeshIndex >= 0)
        {
            meshNodes.Add((node, source.MeshIndex));
        }

        foreach (var child in source.Children)
        {
            var childNode = BuildPrefabNode(parentAssetId, child, ref counter, meshNodes);
            childNode.Parent = node;
            node.Children.Add(childNode);
        }

        return node;
    }

    /// <summary>
    /// Registers every texture the file names as an asset of its own and records the color space
    /// its slot implies, returning one asset id per texture path.
    /// </summary>
    /// <param name="import">The parsed file.</param>
    /// <param name="filePath">Absolute path of the FBX file, which texture paths are looked up from.</param>
    /// <param name="context">The import pipeline.</param>
    /// <returns>Asset ids indexed by texture, <see cref="Guid.Empty"/> where the file is missing.</returns>
    static Guid[] ResolveTextures(FbxImport import, string filePath, IAssetImportContext context)
    {
        var ids = new Guid[import.TexturePaths.Count];

        for (var i = 0; i < import.TexturePaths.Count; i++)
        {
            var texturePath = TexturePathOf(filePath, import.TexturePaths[i]);
            ids[i] = context.EnsureAsset(texturePath);
            if (ids[i] == Guid.Empty)
            {
                continue;
            }

            context.ConfigureTexture(
                texturePath,
                isSrgb: import.SrgbTextures.Contains(i),
                flipGreenChannel: import.GreenFlippedTextures.Contains(i));
        }

        return ids;
    }

    static MaterialAsset BuildMaterial(
        Guid parentAssetId,
        string filePath,
        FbxMaterialInfo material,
        int index,
        Guid[] textureIds,
        IReadOnlyList<AlphaMode?> textureAlpha)
    {
        AssetReference<TextureAsset>? Reference(int textureIndex) =>
            textureIndex < 0 || textureIndex >= textureIds.Length || textureIds[textureIndex] == Guid.Empty
                ? null
                : new AssetReference<TextureAsset> { AssetId = textureIds[textureIndex] };

        return new MaterialAsset
        {
            Id = AssetIdFactory.Derive(parentAssetId, $"material:{index}"),
            RelativePath = $"{Path.GetFileName(filePath)}#material:{index}",
            BaseColorTexture = Reference(material.BaseColor),
            // The base color texture's alpha is the material's opacity; without a readable texture it stays opaque.
            AlphaMode = Reference(material.BaseColor) is null ? AlphaMode.Opaque : textureAlpha[material.BaseColor] ?? AlphaMode.Opaque,
            // ORCA packs roughness and metalness into the green and blue of the legacy specular slot. Red is zero, not
            // occlusion: reading it as such would remove all indirect light.
            MetallicRoughnessTexture = Reference(material.RoughnessMetallic),
            NormalTexture = Reference(material.Normal),
            EmissiveTexture = Reference(material.Emissive),
            EmissiveFactor = material.Emissive >= 0 ? new Vector3(1f, 1f, 1f) : new Vector3(0f, 0f, 0f),
        };
    }
}
