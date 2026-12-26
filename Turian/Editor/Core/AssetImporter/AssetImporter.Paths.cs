namespace Turian.Editor.Core;

public sealed partial class AssetImporter
{
    string ResolveImporterId(string sourceFilePath)
    {
        foreach (var importer in assetImporters)
        {
            if (importer.IsValid(sourceFilePath))
            {
                return importer.GetType().FullName ?? importer.GetType().Name;
            }
        }

        return nameof(GenericAssetImporter);
    }

    void ClearImportDirectory(string importDirectory)
    {
        if (!Directory.Exists(importDirectory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(importDirectory))
        {
            File.Delete(file);
        }

        foreach (var directory in Directory.GetDirectories(importDirectory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    string GetAssetImportDirectory(Guid assetId)
    {
        if (cacheAssetsRootPath is null)
        {
            throw new InvalidOperationException("Asset cache paths were not initialized.");
        }

        return Path.Combine(
            cacheAssetsRootPath,
            cacheByGuidDirectoryName,
            assetId.ToString("N"));
    }

    /// <summary>Where a project's import of an asset lives, beside its <c>import.json</c>.</summary>
    internal static string ImportDirectoryOf(string projectRoot, Guid assetId) =>
        Path.Combine(projectRoot, cacheDirectoryName, cacheAssetsDirectoryName, cacheByGuidDirectoryName, assetId.ToString("N"));

    /// <summary>The name of the manifest each import directory holds.</summary>
    internal const string ImportManifestFileName = importManifestFileName;

    /// <summary>The folder inside an import directory whose files are rewritten in place.</summary>
    internal const string ChildAssetsDirectoryName = childAssetsDirectoryName;

    /// <summary>The version of the import pipeline this host runs.</summary>
    internal const int PipelineVersion = pipelineVersion;

    void CleanupImportedArtifactsForAssetPath(string assetPath)
    {
        var metaPath = GetMetaFilePath(assetPath);
        CleanupImportedArtifactsForMetaPath(metaPath);
    }

    void CleanupImportedArtifactsForMetaPath(string metaPath)
    {
        if (!File.Exists(metaPath))
        {
            return;
        }

        try
        {
            var asset = Asset.Load(metaPath);
            if (asset is not null)
            {
                CleanupImportedArtifactsForAsset(asset);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex, "Failed to clean imported artifacts for {Source}", DisplayPath(GetAssetPathFromMeta(metaPath)));
        }
    }

    void CleanupImportedArtifactsForAsset(Asset asset)
    {
        // The children live inside the import directory and have no meta of their own,
        // so nothing else would ever remove their catalog records.
        assetDatabase.RemoveChildAssets(asset.Id);

        var importDirectory = GetAssetImportDirectory(asset.Id);
        if (!Directory.Exists(importDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(importDirectory, recursive: true);
        }
        catch (Exception ex)
        {
            var source = assetDatabase.TryGetAsset(asset.Id, out var record) && record is not null
                ? record.SourceRelativePath
                : asset.RelativePath;
            logger.LogWarning(
                ex,
                "Failed to delete the imported files of {Source}: {Target}",
                DisplaySource(source, asset.Id),
                DisplayPath(importDirectory));
        }
    }

    void ApplyTypedDefaults(Asset asset, string filePath)
    {
        if (asset is Prefab)
        {
            return;
        }

        if (asset is ModelImportAsset modelImportAsset)
        {
            modelImportAsset.ImportSettings.Format = Path.GetExtension(filePath)
                .TrimStart('.')
                .ToUpperInvariant();
            return;
        }

        if (asset is ModelAssetMeta modelMeta)
        {
            modelMeta.ModelFormat = ModelAssetFormatExtensions.FromFilePath(filePath);
            return;
        }

        if (asset is TextureAssetMeta textureMeta)
        {
            textureMeta.TextureFormat = TextureAssetFormatExtensions.FromFilePath(filePath);
            return;
        }

        if (asset is TextureAsset texture)
        {
            // Stamp the project default into the meta at creation time rather than reading it at
            // bake time: the settings hash is computed from the meta, so a value left outside it
            // would never trigger the reimport that applying it requires. Changing the project
            // default therefore affects newly-imported textures only.
            if (texture.ImportSettings.MaxResolution == 0)
            {
                texture.ImportSettings.MaxResolution =
                    settingsService.Settings?.Get<GraphicsSettings>().TextureMaxResolution ?? 0;
            }

            return;
        }

        if (asset is SoundAssetMeta soundMeta)
        {
            soundMeta.SoundFormat = SoundAssetFormatExtensions.FromFilePath(filePath);
        }
    }

    static Asset CreateDefaultAsset(string filePath)
    {
        if (IsSceneAssetPath(filePath))
        {
            return new Prefab
            {
                RelativePath = filePath
            };
        }

        return new Asset
        {
            RelativePath = filePath
        };
    }

    static bool IsSceneAssetPath(string filePath)
    {
        return filePath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
    }

    void RebuildDatabase()
    {
        if (string.IsNullOrWhiteSpace(assetsRootPath))
        {
            return;
        }

        var started = ImportTiming.Begin();
        assetDatabase.BuildDatabase(assetsRootPath);
        ImportTiming.End("db.rebuild", started);
    }

    void PersistCacheCatalog()
    {
        if (string.IsNullOrWhiteSpace(projectRootPath))
        {
            return;
        }

        var started = ImportTiming.Begin();
        assetDatabase.SaveCatalog(projectRootPath);
        ImportTiming.End("catalog.persist", started);
    }

    static bool IsMetaFilePath(string filePath)
    {
        return filePath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
    }

    static string GetMetaFilePath(string assetPath)
    {
        return $"{assetPath}.meta";
    }

    static string GetAssetPathFromMeta(string metaFilePath)
    {
        return metaFilePath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
            ? metaFilePath[..^".meta".Length]
            : metaFilePath;
    }

    bool ShouldIgnorePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        if (HasIgnoredExtension(path))
        {
            return true;
        }

        if (assetsRootPath is null)
        {
            return false;
        }

        if (PackageRootOf(path) is { } package)
        {
            var fullPath = Path.GetFullPath(path);
            return BrickVerifier.IsUnimported(Path.GetRelativePath(package.Root, fullPath).Replace('\\', '/'));
        }

        return !IsUnderAssetsRoot(path);
    }

    /// <summary>Whether the source belongs to a registered read-only package.</summary>
    /// <param name="sourcePath">The source file or destination path.</param>
    /// <returns>True when its containing package is read-only.</returns>
    public bool IsSourceReadOnly(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        return PackageRootOf(sourcePath) is { ReadOnly: true };
    }

    /// <summary>The installed package whose folder holds <paramref name="path"/>, or null.</summary>
    (string Root, bool ReadOnly)? PackageRootOf(string path)
    {
        var fullPath = Path.GetFullPath(path);
        foreach (var package in packageRoots)
        {
            if (AssetDatabase.IsUnderDirectory(fullPath, package.Root))
            {
                return package;
            }
        }

        if (assetsRootPath is not null && AssetDatabase.IsUnderDirectory(fullPath, assetsRootPath))
        {
            for (var directory = Path.GetDirectoryName(fullPath);
                 directory is not null && AssetDatabase.IsUnderDirectory(directory, assetsRootPath);
                 directory = Path.GetDirectoryName(directory))
            {
                if (File.Exists(Path.Combine(directory, MASS4.Bricks.PackageManifest.FileName)))
                {
                    return (directory, ReadOnly: false);
                }
            }
        }

        return null;
    }

    bool IsUnderAssetsRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(assetsRootPath))
        {
            return false;
        }

        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(assetsRootPath, StringComparison.OrdinalIgnoreCase);
    }

    bool ShouldIgnoreMetaPath(string metaPath)
    {
        var assetPath = GetAssetPathFromMeta(metaPath);
        return HasIgnoredExtension(assetPath) || (!IsUnderAssetsRoot(assetPath) && PackageRootOf(assetPath) is null);
    }

    /// <summary>
    /// Moves metas whose source is gone into the project's trash: the file left while nothing watched the folder, so no
    /// deletion was seen. Script metas stay, because scenes store components by the id in them.
    /// </summary>
    void TrashOrphanedMetas(string folderPath)
    {
        foreach (var metaPath in Directory.GetFiles(folderPath, "*.meta", SearchOption.AllDirectories))
        {
            var sourcePath = GetAssetPathFromMeta(metaPath);
            if (Path.Exists(sourcePath) || ShouldIgnorePath(sourcePath) || PackageRootOf(sourcePath) is { ReadOnly: true })
            {
                continue;
            }

            CleanupImportedArtifactsForMetaPath(metaPath);
            TrashMeta(metaPath);
        }
    }

    void TrashMeta(string metaPath)
    {
        try
        {
            var trash = Directory.CreateDirectory(Path.Combine(cacheRootPath!, "Trash", Guid.NewGuid().ToString("N")));
            File.Move(metaPath, Path.Combine(trash.FullName, Path.GetFileName(metaPath)));
            logger.LogInformation("Moved {MetaFilePath} to the trash, because its asset is gone", DisplayPath(metaPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to remove asset meta file {MetaFilePath}", DisplayPath(metaPath));
        }
    }

    void DeleteMetaFile(string metaPath)
    {
        if (!File.Exists(metaPath))
        {
            return;
        }

        try
        {
            File.Delete(metaPath);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Failed to delete asset meta file {MetaFilePath}", DisplayPath(metaPath));
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogWarning(ex, "Access denied while deleting asset meta file {MetaFilePath}", DisplayPath(metaPath));
        }
    }

    static bool HasIgnoredExtension(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return IgnoredExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What a meta records for its source: the path below the brick or project that holds it, with forward slashes,
    /// so a meta reads the same on every system and never names a machine's folders.
    /// </summary>
    /// <param name="absolutePath">The source file.</param>
    /// <returns>The path to store.</returns>
    internal string StoredPathOf(string absolutePath)
    {
        var fullPath = Path.GetFullPath(absolutePath);
        var root = PackageRootOf(fullPath)?.Root ?? projectRootPath;
        var relative = string.IsNullOrWhiteSpace(root) ? Path.GetFileName(fullPath) : Path.GetRelativePath(root, fullPath);
        return Path.IsPathRooted(relative) ? Path.GetFileName(fullPath) : relative.Replace('\\', '/');
    }

    /// <summary>Whether a meta's stored path names a machine's folders or a system's separators.</summary>
    static bool IsMachineSpecificPath(string stored) =>
        stored.Contains('\\', StringComparison.Ordinal) || stored.StartsWith('/') || (stored.Length > 1 && stored[1] == ':');

    /// <summary>Serializes an asset's meta with the path stored for its source, leaving the loaded asset as it is.</summary>
    /// <param name="asset">The metadata.</param>
    /// <param name="sourcePath">The asset's source file.</param>
    /// <returns>The text of the meta file.</returns>
    internal string SerializeMetaFile(Asset asset, string sourcePath)
    {
        var meta = JsonNode.Parse(SerializeAssetMetadata(asset))!.AsObject();
        meta[nameof(Asset.RelativePath)] = StoredPathOf(sourcePath);
        return meta.ToJsonString(MetaFileOptions);
    }

    static readonly JsonSerializerOptions MetaFileOptions = new() { WriteIndented = true };

    string ToProjectRelativePath(string absolutePath)
    {
        if (string.IsNullOrWhiteSpace(projectRootPath))
        {
            return absolutePath;
        }

        var relative = Path.GetRelativePath(projectRootPath, absolutePath);
        return Path.IsPathRooted(relative) ? relative : relative.Replace('\\', '/');
    }

    /// <summary>Names a path in a log line: project-relative with forward slashes.</summary>
    /// <param name="path">The path to name.</param>
    /// <returns>The display path.</returns>
    string DisplayPath(string? path) => ImportLogNames.Relative(path, projectRootPath);

    /// <summary>Names a source asset in a log line: its project-relative path, then its id in parentheses.</summary>
    /// <param name="sourcePath">The source file.</param>
    /// <param name="assetId">The asset's id.</param>
    /// <returns>The display name.</returns>
    string DisplaySource(string? sourcePath, Guid assetId) =>
        ImportLogNames.Source(sourcePath, assetId, projectRootPath);

    static string ComputeFileHash(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var sha256 = SHA256.Create();
        var hashBytes = sha256.ComputeHash(stream);
        return Convert.ToHexString(hashBytes);
    }

    static string ComputeStringHash(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        using var sha256 = SHA256.Create();
        return Convert.ToHexString(sha256.ComputeHash(bytes));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (syncRoot)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (build is not null)
            {
                build.UserAssembliesChanged -= ImportDeferredAfterCompile;
            }

            folderWatcher?.Dispose();
            folderWatcher = null;
            packageWatchers.ForEach(static watcher => watcher.Dispose());
            packageWatchers = [];
        }
    }

    // ── Inner watcher ──────────────────────────────────────────────────────────

    /// <summary>
    /// A <see cref="ProjectDirectoryWatcher"/> that delegates all file-system events
    /// back to the enclosing <see cref="AssetImporter"/> instance.
    /// </summary>
    sealed class AssetFolderWatcher(ILogger logger, AssetImporter owner)
        : ProjectDirectoryWatcher(logger)
    {
        /// <inheritdoc/>
        protected override NotifyFilters WatcherNotifyFilters =>
            NotifyFilters.FileName
            | NotifyFilters.DirectoryName
            | NotifyFilters.LastWrite
            | NotifyFilters.CreationTime;

        /// <inheritdoc/>
        protected override string LogName(string path) => owner.DisplayPath(path);

        /// <inheritdoc/>
        protected override void OnFileCreated(FileSystemEventArgs e) => owner.OnWatcherCreated(e);

        /// <inheritdoc/>
        protected override void OnFileChanged(FileSystemEventArgs e) => owner.OnWatcherChanged(e);

        /// <inheritdoc/>
        protected override void OnFileDeleted(FileSystemEventArgs e) => owner.OnWatcherDeleted(e);

        /// <inheritdoc/>
        protected override void OnFileRenamed(RenamedEventArgs e) => owner.OnWatcherRenamed(e);
    }
}
