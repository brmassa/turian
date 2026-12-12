namespace Turian.Tests;

/// <summary>"Add Preset…": the asset type is in the Create menu and creating it writes a preset asset with an id.</summary>
[Collection(SerialTests.Name)]
public sealed class GameViewPresetCreateTests : IDisposable
{
    readonly string project = Directory.CreateTempSubdirectory("turian-gameview-preset-").FullName;
    readonly SettingsService settings = new();
    readonly BuildManager build;
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly ILogger logger = Substitute.For<ILogger>();

    /// <summary>Opens a project the catalog can write into.</summary>
    public GameViewPresetCreateTests()
    {
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
        var app = new AppSettings { ProjectAbsoluteDir = project };
        settings.Set(app);
        build = new BuildManager(app, logger);
        importer = new AssetImporter(logger, database, settings, build);
        importer.StopMonitoring();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        importer.Dispose();
        build.Dispose();
        Directory.Delete(project, recursive: true);
    }

    /// <summary>
    /// The preset type is listed under Game View/Preset, and CreateAsset returns the id of the file it wrote, which the
    /// Game view lists at once even with the file watcher stopped.
    /// </summary>
    [Fact]
    public void PresetAssetIsInTheCreateMenuAndCreatesAFileWithAnId()
    {
        var assets = Path.Combine(project, "Assets");
        using var catalog = new AssetCreationCatalog(new AssetFileSystem(settings, importer), settings, build, logger, []);

        var kind = Assert.Single(catalog.Kinds, static k => k.PayloadType == typeof(GameViewPresetAsset));
        Assert.Equal("Game View/Preset", kind.MenuPath);

        var presets = new GameViewPresetCatalog(database, importer);
        Assert.Equal(GameViewPresets.BuiltIn.Count, presets.Presets.Count);

        var (id, path) = Assert.NotNull(GameViewPresets.CreateAsset(catalog, assets, importer));

        Assert.StartsWith(GameViewPresets.AssetIdPrefix, id, StringComparison.Ordinal);
        Assert.True(Guid.TryParse(id.AsSpan(GameViewPresets.AssetIdPrefix.Length), out _));
        var file = Assert.Single(Directory.GetFiles(assets, "NewGameViewPreset*"),
            static f => !f.EndsWith(".meta", StringComparison.Ordinal));
        Assert.Equal(file, path);
        Assert.True(File.Exists(file + ".meta"));
        presets.Invalidate();
        Assert.Contains(presets.Presets, preset => preset.Id == id && preset.Custom);
    }
}
