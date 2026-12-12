namespace Gaya.Plugin.Turian;

/// <summary>The project's custom Game view presets, stored as <see cref="GameViewPresetAsset"/> files.</summary>
static partial class GameViewPresets
{
    /// <summary>The id prefix of a preset that comes from a project asset.</summary>
    public const string AssetIdPrefix = "asset:";

    /// <summary>The built-ins followed by every preset asset of the project, sorted by name.</summary>
    /// <param name="assets">The project's asset database; null lists the built-ins only.</param>
    public static IReadOnlyList<GameViewPreset> All(AssetDatabase? assets)
    {
        if (assets is null || !TypeRegistry.TryGetId(typeof(GameViewPresetAsset), out var typeId))
        {
            return BuiltIn;
        }

        var custom = new List<GameViewPreset>();
        foreach (var record in assets.GetAssetsSnapshot().Where(r => r.DataAssetPayloadTypeId == typeId))
        {
            var path = Path.Combine(record.ProjectRootPath, record.SourceRelativePath);
            if (File.Exists(path) && Serializer.Load<DataAsset>(path) is GameViewPresetAsset asset)
            {
                custom.Add(asset.ToPreset(record.AssetId, Path.GetFileNameWithoutExtension(path)));
            }
        }

        return [.. BuiltIn, .. custom.OrderBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Creates a preset asset (Device 1080x2400, no insets) in the directory through the asset browser's Create
    /// path and imports it at once, so it is listed without waiting for the file watcher.
    /// </summary>
    /// <param name="creation">The asset browser's creation service.</param>
    /// <param name="directory">The absolute folder to create it in, usually the project's assets folder.</param>
    /// <param name="importer">Registers the new file in the asset database now; null leaves it to the watcher.</param>
    /// <returns>The preset id and the file written, or null when it could not be written.</returns>
    public static (string Id, string Path)? CreateAsset(AssetCreationCatalog creation, string directory,
        AssetImporter? importer = null)
    {
        ArgumentNullException.ThrowIfNull(creation);
        var kind = creation.Kinds.FirstOrDefault(static k => k.PayloadType == typeof(GameViewPresetAsset));
        if (kind is null || creation.CreateAt(kind, directory) is not { } path
            || Serializer.Load<Asset>(path + ".meta") is not { } meta)
        {
            return null;
        }

        importer?.ReimportNow(path, overwriteExisting: false);
        return (AssetIdPrefix + meta.Id.ToString("D"), path);
    }

    /// <summary>Converts a preset asset to a Game view preset with the id <c>asset:&lt;guid&gt;</c>.</summary>
    /// <param name="asset">The asset's payload.</param>
    /// <param name="assetId">The asset's id.</param>
    /// <param name="assetName">The name shown in the menu, usually the file name.</param>
    public static GameViewPreset ToPreset(this GameViewPresetAsset asset, Guid assetId, string assetName)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var kind = asset.Kind switch
        {
            GameViewPresetAssetKind.Aspect => GameViewPresetKind.Aspect,
            GameViewPresetAssetKind.Resolution => GameViewPresetKind.Resolution,
            _ => GameViewPresetKind.Device,
        };
        var device = kind == GameViewPresetKind.Device;
        return new GameViewPreset(AssetIdPrefix + assetId.ToString("D"), assetName, kind,
            Math.Max(asset.Width, 1), Math.Max(asset.Height, 1),
            device ? new SafeAreaInsets(asset.SafeAreaLeft, asset.SafeAreaTop, asset.SafeAreaRight,
                asset.SafeAreaBottom) : default,
            device ? Math.Max(asset.CornerRadius, 0f) : 0f,
            device && asset.HasLandscapeSafeArea
                ? new SafeAreaInsets(asset.LandscapeLeft, asset.LandscapeTop, asset.LandscapeRight,
                    asset.LandscapeBottom)
                : null,
            device && asset.HasCutout
                ? new GameViewCutout(asset.CutoutX, asset.CutoutY, asset.CutoutWidth, asset.CutoutHeight,
                    asset.CutoutRadius)
                : null,
            Custom: true);
    }
}
