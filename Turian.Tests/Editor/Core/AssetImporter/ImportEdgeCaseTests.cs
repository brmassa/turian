namespace Turian.Tests;

/// <summary>Verifies how importing copes with the less common encodings and with files it cannot use.</summary>
public sealed class ImportEdgeCaseTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("turian-import-edge-").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>Accessors read normalized integers from embedded and neighbouring buffers.</summary>
    [Theory]
    [InlineData(5120, "gQ==", -1f)]
    [InlineData(5121, "/w==", 1f)]
    [InlineData(5123, "//8=", 1f)]
    public void AccessorsDecodeNormalizedIntegers(int componentType, string data, float expected)
    {
        File.WriteAllBytes(Path.Combine(folder, "a b.bin"), Convert.FromBase64String(data));
        var length = Convert.FromBase64String(data).Length;
        foreach (var uri in new[] { "a%20b.bin", $"data:application/octet-stream;base64,{data}" })
        {
            using var document = Accessor(uri, componentType, length);

            var values = new GltfData(Path.Combine(folder, "model.gltf"), document.RootElement).Floats(0);

            Assert.Equal(expected, Assert.Single(values), 1e-5f);
        }
    }

    /// <summary>A component type animations cannot hold is refused.</summary>
    [Fact]
    public void AccessorsRefuseUnknownComponents()
    {
        using var document = Accessor("data:;base64,AAAAAA==", 5124, 4);
        var data = new GltfData(Path.Combine(folder, "model.gltf"), document.RootElement);

        Assert.Throws<InvalidDataException>(() => data.Floats(0));
    }

    static JsonDocument Accessor(string uri, int componentType, int length) => JsonDocument.Parse($$"""
        {"buffers":[{"uri":"{{uri}}","byteLength":{{length}}}],
         "bufferViews":[{"buffer":0,"byteLength":{{length}}}],
         "accessors":[{"bufferView":0,"componentType":{{componentType}},"count":1,"type":"SCALAR"}]}
        """);

    /// <summary>Weight keys give no track on a node without targets, or when their count does not fit.</summary>
    [Fact]
    public void WeightKeysThatFitNoTargetAreSkipped()
    {
        using var document = JsonDocument.Parse("""
            {"nodes":[{},{"mesh":0},{"mesh":1}],
             "meshes":[{"primitives":[{}]},{"primitives":[{"targets":[{},{}]}]}]}
            """);
        var channels = typeof(GltfModelImporter).GetMethod("WeightChannels",
            BindingFlags.Static | BindingFlags.NonPublic)!;

        for (var node = 0; node < 3; node++)
        {
            var found = (System.Collections.IEnumerable)channels.Invoke(null,
                [document.RootElement, node, 0, AnimationInterpolation.Linear, new float[] { 0 }, new float[] { 1 }])!;

            Assert.Empty(found.Cast<object>());
        }
    }

    /// <summary>Clips with the same or no name get names of their own.</summary>
    [Fact]
    public void ClipNamesAreUnique()
    {
        HashSet<string> taken = [];

        Assert.Equal("Walk", ModelAnimationAssets.UniqueName("Walk", 0, taken));
        Assert.Equal("Walk (2)", ModelAnimationAssets.UniqueName("Walk", 1, taken));
        Assert.Equal("Animation 2", ModelAnimationAssets.UniqueName("", 2, taken));
    }

    /// <summary>A meta that cannot be read leaves its asset listed without metadata.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("""{"__TypeId":"9c1f6a52-0000-4000-8000-000000000001"}""")]
    public void UnreadableMetaListsTheBareAsset(string meta)
    {
        var path = Path.Combine(folder, "notes.txt");
        File.WriteAllText(path, "a");
        File.WriteAllText($"{path}.meta", meta);
        var settings = new SettingsService();
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), settings);

        var entry = Assert.Single(new AssetFileSystem(settings, importer).ScanDirectory(folder));

        Assert.Null(entry.AssetMetadata);
    }

    /// <summary>An orphaned meta that cannot be moved to the trash stays, and the scan goes on.</summary>
    [Fact]
    public void AMetaThatCannotBeTrashedStays()
    {
        ProjectPackages.OptOutOfDefault(folder, ProjectPackages.RenderBrick);
        var assets = Directory.CreateDirectory(Path.Combine(folder, "Assets")).FullName;
        var meta = Path.Combine(assets, "gone.txt.meta");
        File.WriteAllText(meta, "{}");
        var settings = new SettingsService();
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), settings);
        settings.Set(new AppSettings { ProjectAbsoluteDir = folder });
        Directory.CreateDirectory(Path.Combine(folder, ".Cache"));
        File.WriteAllText(Path.Combine(folder, ".Cache", "Trash"), "a file where the folder goes");

        importer.GenerateMetaFiles(assets);

        Assert.True(File.Exists(meta));
    }
}
