namespace Gaya.Plugin.Turian;

/// <summary>
/// The Game view's preset list, cached because reading the project's preset assets touches the disk. It rereads only
/// when the asset importer reports a change, so a preset created, edited or deleted in the project shows up on the
/// next frame without polling.
/// </summary>
sealed class GameViewPresetCatalog
{
    readonly AssetDatabase? assets;
    IReadOnlyList<GameViewPreset>? cached;
    volatile bool stale;

    /// <summary>Lists the built-ins and the project's preset assets, rereading on the importer's change events.</summary>
    /// <param name="assets">The project's asset database; null lists the built-ins only.</param>
    /// <param name="importer">Reports files added, removed or moved; null when only <see cref="Invalidate"/> refreshes.</param>
    public GameViewPresetCatalog(AssetDatabase? assets, AssetImporter? importer = null)
    {
        this.assets = assets;
        if (assets is not null)
        {
            assets.AssetReimported += _ => Invalidate();
        }

        if (importer is not null)
        {
            importer.AssetsChanged += Invalidate;
        }
    }

    /// <summary>The built-in presets followed by the project's preset assets.</summary>
    public IReadOnlyList<GameViewPreset> Presets
    {
        get
        {
            if (cached is null || stale)
            {
                // Cleared before reading, so a change raised during the read is not lost.
                stale = false;
                cached = GameViewPresets.All(assets);
            }

            return cached;
        }
    }

    /// <summary>Marks the list out of date, so the next read loads it again. Safe from any thread.</summary>
    public void Invalidate() => stale = true;

    /// <summary>The preset with the id, or Free when the id is null or no longer exists.</summary>
    /// <param name="id">The preset id stored in the settings.</param>
    public GameViewPreset Find(string? id) => GameViewPresets.Find(id, Presets);
}
