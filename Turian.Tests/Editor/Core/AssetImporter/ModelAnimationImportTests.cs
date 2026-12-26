namespace Turian.Tests;

/// <summary>Verifies the skeleton, skin, clip and prefab children importers derive from rigged files.</summary>
public sealed class ModelAnimationImportTests : IDisposable
{
    static readonly Guid modelId = Guid.NewGuid();
    readonly string folder = Directory.CreateTempSubdirectory("turian-animation-import-").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(folder, recursive: true);

    static List<Asset> Children(IAssetImporter importer, string path) =>
        [.. importer.CreateChildAssets(modelId, path, IAssetImportContext.None)];

    static Node PrefabOf(IAssetImporter importer, string path) => Serializer.LoadData<Node>(
        importer.CreateChildAssetContent(modelId, Children(importer, path).OfType<Prefab>().Single(), path)!)!;

    static IEnumerable<Node> Walk(Node node) => node.Children.SelectMany(Walk).Prepend(node);

    string Glb(bool withMesh = true)
    {
        var path = Path.Combine(folder, withMesh ? "rig.glb" : "clips.glb");
        SkinnedGltfFixture.Save(path, withMesh);
        return path;
    }

    // Assimp's own exporter turns the glb into the ASCII FBX under test.
    unsafe string Fbx(bool twin = false)
    {
        var path = Path.Combine(folder, "rig.fbx");
        var api = AssimpModelConverter.Api;
        var glb = Glb();
        if (twin)
        {
            SkinnedGltfFixture.Save(glb, twin: true);
        }

        var scene = api.ImportFile(glb, 0u);
        try
        {
            Assert.Equal(Silk.NET.Assimp.Return.Success, api.ExportScene(scene, "fbxa", path, 0));
        }
        finally
        {
            api.ReleaseImport(scene);
        }

        return path;
    }

    /// <summary>The skeleton lists the prefab's nodes in order, and the skin and components point into it.</summary>
    [Fact]
    public void Gltf_SkeletonSkinAndPrefabAgree()
    {
        var importer = new GltfModelImporter();
        var path = Glb();

        var children = Children(importer, path);
        var skeleton = children.OfType<SkeletonAsset>().Single();
        var skin = children.OfType<SkinAsset>().Single();
        var clip = children.OfType<AnimationClipAsset>().Single();
        var root = PrefabOf(importer, path);

        Assert.Equal(["Root", "Tip", "Body"], skeleton.Names);
        Assert.Equal([-1, 0, -1], skeleton.Parents);
        Assert.Equal(skeleton.Names, Walk(root).Skip(1).Select(static node => node.Name));
        Assert.Equal([0, 1], skin.Joints);
        Assert.Equal(new Vector3(0f, -1f, 0f), skin.InverseBinds[1].Translation);
        Assert.Equal(new Bounds(new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f)), skin.JointBounds[0]);
        Assert.Equal(new Bounds(Vector3.Zero, new Vector3(1f, 1f, 0f)), skin.JointBounds[1]);
        var component = Walk(root).Single(static node => node.Name == "Body").GetComponent<SkinnedModelComponent>()!;
        Assert.Equal(skin.Id, component.Skin!.AssetId);
        Assert.Equal(root.Id, component.SkeletonRoot!.Id);
        var animator = root.GetComponent<AnimatorComponent>()!;
        Assert.Equal(skeleton.Id, animator.Skeleton!.AssetId);
        Assert.Equal(clip.Id, animator.Clip!.AssetId);
        Assert.Equal(children.Select(static c => c.Id), Children(importer, path).Select(static c => c.Id));
    }

    /// <summary>Scenes store overrides against component ids, so two imports of one file must agree on them.</summary>
    [Fact]
    public void Gltf_ComponentIdsSurviveReimport()
    {
        var path = Glb();

        var first = Walk(PrefabOf(new GltfModelImporter(), path)).SelectMany(static node => node.Components);
        var second = Walk(PrefabOf(new GltfModelImporter(), path)).SelectMany(static node => node.Components);

        Assert.Equal(first.Select(static c => c.Id), second.Select(static c => c.Id));
    }

    /// <summary>A joint that moves no vertex has empty bounds, which JSON must be able to store.</summary>
    [Fact]
    public void Skin_WithEmptyJointBoundsRoundTrips()
    {
        var skin = new SkinAsset { JointBounds = [Bounds.Empty, new Bounds(Vector3.Zero, Vector3.One)] };

        var loaded = Serializer.LoadData<SkinAsset>(Serializer.Serialize<Asset>(skin))!;

        Assert.Equal(skin.JointBounds, loaded.JointBounds);
        Assert.True(loaded.JointBounds[0].IsEmpty);
    }

    /// <summary>All three interpolations survive; a midpoint key and a rest-valued track are dropped.</summary>
    [Fact]
    public void Gltf_ClipKeepsInterpolationsAndReduces()
    {
        var importer = new GltfModelImporter();
        var path = Glb();

        var clip = Children(importer, path).OfType<AnimationClipAsset>().Single();

        Assert.EndsWith("#animation:Wave", clip.RelativePath, StringComparison.Ordinal);
        Assert.Equal(1f, clip.Duration, 5);
        Assert.Equal(
            [AnimationInterpolation.Linear, AnimationInterpolation.Step, AnimationInterpolation.CubicSpline],
            clip.Tracks.Select(static track => track.Interpolation));
        Assert.Equal([2, 3, 3], clip.Tracks.Select(static track => track.KeyCount));
        Assert.Equal(0f, clip.Times[0]);
        var rotation = clip.Tracks[1];
        Assert.Equal(1f, clip.Values[rotation.ValueStart + 10], 4);
        Assert.NotNull(importer.CreateChildAssetBinaryContent(modelId, clip, path));
    }

    /// <summary>A file with joints and a clip but no mesh still yields a skeleton, the clip and a prefab.</summary>
    [Fact]
    public void Gltf_AnimationOnlyFileYieldsSkeletonClipAndPrefab()
    {
        var importer = new GltfModelImporter();
        var path = Glb(withMesh: false);

        var children = Children(importer, path);

        Assert.Single(children.OfType<SkeletonAsset>());
        Assert.Single(children.OfType<AnimationClipAsset>());
        Assert.Empty(children.OfType<SkinAsset>());
        Assert.NotNull(PrefabOf(importer, path).GetComponent<AnimatorComponent>()!.Clip);
    }

    /// <summary>Turning animation import off leaves out the clips and the animator's clip.</summary>
    [Fact]
    public void Gltf_ImportAnimationsOffSkipsClips()
    {
        var importer = new GltfModelImporter();
        var path = Glb();
        var meta = (ModelImportAsset)importer.CreateAsset(path);
        meta.ImportSettings.ImportAnimations = false;
        File.WriteAllText($"{path}.meta", Serializer.Serialize<Asset>(meta));

        Assert.Empty(Children(importer, path).OfType<AnimationClipAsset>());
        Assert.Null(PrefabOf(importer, path).GetComponent<AnimatorComponent>()!.Clip);
    }

    /// <summary>The bone map and reference pose of the meta file reach the skeleton on reimport.</summary>
    [Fact]
    public void Gltf_BoneMapAndReferencePoseComeFromTheMeta()
    {
        var importer = new GltfModelImporter();
        var path = Glb();
        var meta = (ModelImportAsset)importer.CreateAsset(path);
        var unchanged = AssetImporter.ImportSettingsOf(meta);
        meta.ImportSettings.BoneMap =
        [
            new() { Bone = HumanoidBone.Hips, Node = "Root" },
            new() { Bone = HumanoidBone.Head, Node = "gone" },
        ];
        var reference = Guid.NewGuid();
        meta.ImportSettings.ReferencePose = new AssetReference<SkeletonAsset>(reference);
        var changed = AssetImporter.ImportSettingsOf(meta);
        File.WriteAllText($"{path}.meta", Serializer.Serialize(meta));

        var loaded = ((ModelImportAsset)Asset.Load($"{path}.meta")!).ImportSettings;
        var skeleton = Children(importer, path).OfType<SkeletonAsset>().Single();

        Assert.NotEqual(unchanged, changed);
        Assert.Equal(["Root", "gone"], loaded.BoneMap.Select(static item => item.Node));
        Assert.Equal(reference, skeleton.ReferencePose!.AssetId);
        // Two joints are not a whole humanoid, with or without the map.
        Assert.Empty(skeleton.Humanoid);
    }

    /// <summary>A bone map that completes a rig makes the reimported skeleton humanoid.</summary>
    [Fact]
    public void Skeleton_BoneMapChangesHumanoid()
    {
        var (names, parents) = AnimationTestRigs.Tree("0:a 1:b 2:c 2:d 3:e 4:f 2:g 3:h 4:i 1:j 2:k 3:l 1:m 2:n 3:o");
        var path = Path.Combine(folder, "rig.glb");
        List<Transform> rest = [.. names.Select(static _ => Transform.Identity)];
        SkeletonAsset Build() =>
            ModelAnimationAssets.Skeleton(modelId, path, [.. names], [.. parents], rest);
        Assert.Empty(Build().Humanoid);
        var meta = new ModelImportAsset();
        meta.ImportSettings.BoneMap =
        [
            .. HumanoidMapper.Required.Zip(names, static (bone, node) =>
                new HumanoidBoneOverride { Bone = bone, Node = node }),
        ];
        File.WriteAllText($"{path}.meta", Serializer.Serialize(meta));

        var humanoid = Build().Humanoid;

        Assert.Equal(1, humanoid[(int)HumanoidBone.Spine]);
        Assert.Equal(-1, humanoid[(int)HumanoidBone.Neck]);
    }

    /// <summary>A rigged FBX yields a skeleton matching its prefab, a skin over its joints and a clip.</summary>
    [Fact]
    public void Fbx_SkeletonSkinClipAndPrefabAgree()
    {
        var path = Fbx();
        var importer = new FbxModelImporter();
        var cache = Directory.CreateDirectory(Path.Combine(folder, "cache")).FullName;
        importer.ImportToCache(new ModelImportAsset(), path, cache);

        var children = Children(importer, path);
        var skeleton = children.OfType<SkeletonAsset>().Single();
        var skin = children.OfType<SkinAsset>().Single();
        var clip = children.OfType<AnimationClipAsset>().First();
        var root = PrefabOf(importer, path);

        Assert.Equal(skeleton.Names, Walk(root).Skip(1).Select(static node => node.Name));
        Assert.Equal(["Root", "Tip"], skin.Joints.Select(joint => skeleton.Names[joint]));
        Assert.NotEmpty(clip.Tracks);
        Assert.InRange(clip.Duration, 1f, 1.5f);
        Assert.Single(Walk(root), static node => node.GetComponent<SkinnedModelComponent>() is not null);
        Assert.Equal(clip.Id, root.GetComponent<AnimatorComponent>()!.Clip!.AssetId);
        var model = GltfModelReader.Load(Path.Combine(cache, "primary.glb"));
        Assert.Equal(model.Vertices.Length, model.SkinVertices.Length);
    }

    /// <summary>Meshes bound to the same joints in the same pose share one skin.</summary>
    [Fact]
    public void Fbx_MeshesWithTheSameBindsShareASkin()
    {
        var path = Fbx(twin: true);
        var importer = new FbxModelImporter();
        importer.ImportToCache(new ModelImportAsset(), path,
            Directory.CreateDirectory(Path.Combine(folder, "cache")).FullName);

        var skin = Children(importer, path).OfType<SkinAsset>().Single();

        Assert.Equal(new Bounds(Vector3.Zero, new Vector3(1f, 1f, 0f)), skin.JointBounds[1]);
        Assert.Equal(2, Walk(PrefabOf(importer, path))
            .Count(static node => node.GetComponent<SkinnedModelComponent>() is not null));
    }
}
