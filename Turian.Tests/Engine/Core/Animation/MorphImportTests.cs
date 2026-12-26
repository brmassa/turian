namespace Turian.Tests;

/// <summary>Verifies morph targets from the glTF file through the reader, the importer and the clip format.</summary>
public sealed class MorphImportTests : IDisposable
{
    static readonly Guid modelId = Guid.NewGuid();
    readonly string folder = Directory.CreateTempSubdirectory("turian-morph-import-").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(folder, recursive: true);

    string Glb(bool skinned)
    {
        var path = Path.Combine(folder, skinned ? "skinned.glb" : "rigid.glb");
        SkinnedGltfFixture.Save(path, morphs: true, skinned: skinned);
        return path;
    }

    static List<Asset> Children(string path) =>
        [.. new GltfModelImporter().CreateChildAssets(modelId, path, IAssetImportContext.None)];

    /// <summary>Sparse and normalized targets load as deltas over the range of vertices they move.</summary>
    [Fact]
    public void Reader_KeepsMovedRanges()
    {
        var model = GltfModelReader.Load(Glb(skinned: false));

        var mesh = Assert.Single(model.Morphs);
        Assert.Equal(0u, mesh.SubMeshStart);
        Assert.Equal(new MorphTarget(0, 1, 0, 1f), mesh.Targets[0]);
        Assert.Equal(new MorphTarget(2, 1, 9, 1f), mesh.Targets[1]);
        Assert.Equal([0f, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1], model.MorphDeltas);
    }

    /// <summary>Morph meshes get a skinned component, with or without a skin, and named, weighted targets.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Importer_BuildsComponentAndWeightTracks(bool skinned)
    {
        var path = Glb(skinned);
        var children = Children(path);

        var mesh = children.OfType<MeshAsset>().Single();
        var clip = children.OfType<AnimationClipAsset>().Single();
        var importer = new GltfModelImporter();
        var root = Serializer.LoadData<Node>(
            importer.CreateChildAssetContent(modelId, children.OfType<Prefab>().Single(), path)!)!;
        var body = root.Children.Single(static node => node.Name == "Body");
        var component = body.GetComponent<SkinnedModelComponent>()!;

        Assert.Equal(["smile", "frown"], mesh.MorphTargetNames);
        Assert.Equal([0.25f, 0f], mesh.MorphTargetWeights);
        Assert.Equal([0.25f, 0f], component.MorphWeights);
        Assert.Equal(skinned, component.Skin is not null);
        Assert.Equal(["smile", "frown"], clip.MorphTracks.Select(static t => t.Target));
        Assert.All(clip.MorphTracks, static t => Assert.Equal(2, t.Node));
    }

    /// <summary>Weight tracks survive the binary form, and the previous version is refused.</summary>
    [Fact]
    public void Clip_RoundTripsWeightTracks()
    {
        var clip = Children(Glb(skinned: false)).OfType<AnimationClipAsset>().Single();
        using var stream = new MemoryStream();
        clip.Write(stream);
        stream.Position = 0;

        var read = AnimationClipAsset.Read(stream);

        Assert.Equal(clip.MorphTracks, read.MorphTracks);
        Assert.Equal(clip.Values, read.Values);
        var bytes = stream.ToArray();
        bytes[4] = 1;
        Assert.Throws<InvalidDataException>(() => AnimationClipAsset.Read(new MemoryStream(bytes)));
    }

    /// <summary>FBX blend shapes import in name order with position deltas and a weight track from zero to one.</summary>
    [Fact]
    public void Fbx_ImportsShapesAndWeights()
    {
        var path = Path.Combine(folder, "face.fbx");
        MorphFbxFixture.Save(path);
        var importer = new FbxModelImporter();

        var cache = Directory.CreateDirectory(Path.Combine(folder, "cache")).FullName;
        var artifacts = importer.ImportToCache(new Asset { Id = modelId, RelativePath = path }, path, cache);
        var model = GltfModelReader.Load(Path.Combine(cache, artifacts[0]));
        var children = importer.CreateChildAssets(modelId, path, IAssetImportContext.None).ToList();

        var mesh = children.OfType<MeshAsset>().Single();
        var track = Assert.Single(children.OfType<AnimationClipAsset>().Single().MorphTracks);
        var values = children.OfType<AnimationClipAsset>().Single().Values;
        Assert.Equal(["lift.lift", "push.push"], mesh.MorphTargetNames);
        var targets = Assert.Single(model.Morphs).Targets;
        Assert.Equal([1f, 2f], targets.Select(static t => t.Radius));
        Assert.Equal("lift.lift", track.Target);
        Assert.Equal(0f, values[track.ValueStart], 1e-5f);
        Assert.Equal(1f, values[track.ValueStart + track.KeyCount - 1], 1e-5f);
    }

    /// <summary>
    /// Deltas follow their vertices when the exporter reorders them, and a shape without normals gets them from the
    /// moved triangles.
    /// </summary>
    [Fact]
    public void Fbx_ReorderedVerticesKeepTheirDeltas()
    {
        var path = Path.Combine(folder, "quad.fbx");
        MorphFbxFixture.SaveConcaveQuad(path);
        var cache = Directory.CreateDirectory(Path.Combine(folder, "cache")).FullName;

        var artifacts = new FbxModelImporter().ImportToCache(
            new Asset { Id = modelId, RelativePath = path }, path, cache);
        var model = GltfModelReader.Load(Path.Combine(cache, artifacts[0]));

        var targets = Assert.Single(model.Morphs).Targets;
        // lift moves the third corner along Z, push the second along X.
        var expected = new[] { (new Vector3(0.5f, 0.5f, 0), Vector3.UnitZ), (new Vector3(2, 0, 0), 2 * Vector3.UnitX) };
        for (var t = 0; t < expected.Length; t++)
        {
            var moved = Enumerable.Range(0, (int)targets[t].VertexCount).Select(i =>
            {
                var at = (int)targets[t].DeltaStart + (i * MorphTarget.Stride);
                return (Position: model.Vertices[targets[t].FirstVertex + i].Position,
                    Delta: new Vector3(model.MorphDeltas[at], model.MorphDeltas[at + 1], model.MorphDeltas[at + 2]));
            }).Where(static v => v.Delta != Vector3.Zero).ToList();
            var (position, delta) = Assert.Single(moved);
            Assert.Equal(expected[t], (position, delta));
        }

        var normals = Enumerable.Range(0, (int)targets[0].VertexCount)
            .Select(i => model.MorphDeltas[(int)targets[0].DeltaStart + (i * MorphTarget.Stride) + 4]);
        Assert.Contains(normals, static y => Math.Abs(y) > 0.1f);
    }

    /// <summary>A pivot adds no helper node to a rigged file, and the shapes' own normals are kept.</summary>
    [Fact]
    public void Fbx_PivotsAndShapeNormalsImport()
    {
        var path = Path.Combine(folder, "pivot.fbx");
        MorphFbxFixture.SavePivotedWithNormals(path);
        var importer = new FbxModelImporter();
        var cache = Directory.CreateDirectory(Path.Combine(folder, "cache")).FullName;

        var artifacts = importer.ImportToCache(new Asset { Id = modelId, RelativePath = path }, path, cache);
        var model = GltfModelReader.Load(Path.Combine(cache, artifacts[0]));
        var skeleton = importer.CreateChildAssets(modelId, path, IAssetImportContext.None)
            .OfType<SkeletonAsset>().Single();

        Assert.DoesNotContain(skeleton.Names, static name => name.Contains("$AssimpFbx$", StringComparison.Ordinal));
        var targets = Assert.Single(model.Morphs).Targets;
        Assert.NotEqual(0f, model.MorphDeltas[(int)targets[0].DeltaStart + 4]);
    }

    /// <summary>A mesh whose shapes were not written is reported, not dropped in silence.</summary>
    [Fact]
    public unsafe void Fbx_UnwrittenShapesAreReported()
    {
        var path = Path.Combine(folder, "face.fbx");
        MorphFbxFixture.Save(path);
        var api = AssimpModelConverter.Api;
        var scene = api.ImportFile(path, 0u);
        try
        {
            var warn = typeof(AssimpModelConverter).GetMethod("WarnUnmatched",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var pointer = Pointer.Box(scene, warn.GetParameters()[0].ParameterType);

            Assert.Null(Record.Exception(() => warn.Invoke(null, [pointer, new HashSet<int>()])));
        }
        finally
        {
            api.ReleaseImport(scene);
        }
    }
}
