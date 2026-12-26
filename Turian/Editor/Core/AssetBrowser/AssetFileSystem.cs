namespace Turian.Editor.Core;

/// <summary>
/// Pure file-system operations for asset management: create, delete, rename,
/// move, duplicate, paste, and unique-path resolution.
/// </summary>
public sealed partial class AssetFileSystem(SettingsService settingsService, AssetImporter assetImporter)
{
    const string sceneExtension = ".prefab";
    const string materialExtension = ".material";
    const string defaultScene = "New Scene";
    const string defaultMaterial = "New Material";
    const string defaultFolder = "New Folder";

    ClipboardEntry? clipboard;

    /// <summary>Reports a successful move so browser navigation and favorites follow undo and redo.</summary>
    public event Action<string, string>? PathMoved;

    /// <summary>
    /// The default folder name to use when creating new folders.
    /// </summary>
    public string DefaultFolderName => defaultFolder;

    /// <summary>
    /// The default scene name to use when creating new scenes.
    /// </summary>
    public string DefaultSceneName => defaultScene;

    /// <summary>The name a newly created material is given.</summary>
    public string DefaultMaterialName => defaultMaterial;

    // ── Clipboard ─────────────────────────────────────────────────────────────

    /// <summary>Copies the path to the internal clipboard.</summary>
    public void Copy(string absolutePath)
    {
        clipboard = new ClipboardEntry(absolutePath, ClipboardOp.Copy);
    }

    /// <summary>Cuts the path to the internal clipboard.</summary>
    public void Cut(string absolutePath)
    {
        clipboard = new ClipboardEntry(absolutePath, ClipboardOp.Cut);
    }

    /// <summary>Returns whether a paste is currently possible.</summary>
    public bool CanPaste() =>
        clipboard is not null
        && (File.Exists(clipboard.SourcePath) || Directory.Exists(clipboard.SourcePath));

    /// <summary>The path the clipboard content came from, or null when the clipboard is empty.</summary>
    public string? ClipboardSource => clipboard?.SourcePath;

    /// <summary>Whether the clipboard content is moved rather than copied when pasted.</summary>
    public bool ClipboardIsCut => clipboard?.Op == ClipboardOp.Cut;

    /// <summary>Pastes the clipboard content into <paramref name="targetDirectory"/>.</summary>
    /// <returns>The pasted entry's path, or null when nothing was pasted.</returns>
    public string? Paste(string targetDirectory)
    {
        if (!CanPaste() || clipboard is null)
        {
            return null;
        }

        var src = clipboard.SourcePath;
        var isDir = Directory.Exists(src);
        var dest = GetUniquePath(targetDirectory, Path.GetFileName(src), isDir);

        if (string.Equals(src, dest, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            switch (clipboard.Op)
            {
                case ClipboardOp.Copy:
                    if (isDir)
                    {
                        DuplicateDirectory(src, dest);
                    }
                    else
                    {
                        DuplicateAssetWithNewMetadata(src, dest);
                    }

                    break;
                case ClipboardOp.Cut:
                    MoveEntry(src, dest, isDir);
                    clipboard = null;
                    break;
                default:
                    return null;
            }
            return dest;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to paste into {Path}", targetDirectory);
            return null;
        }
    }

    /// <summary>
    /// Moves a file or folder into the project's trash instead of deleting it, keeping its meta file and asset id, so
    /// the deletion can be undone.
    /// </summary>
    /// <param name="absolutePath">The file or folder to remove.</param>
    /// <returns>Where it now lies in the trash, or null when it could not be moved.</returns>
    public string? MoveToTrash(string absolutePath)
    {
        if (settingsService.Settings?.ProjectAbsoluteDir is not { } project)
        {
            return null;
        }

        var isDirectory = Directory.Exists(absolutePath);
        if (!isDirectory && !File.Exists(absolutePath))
        {
            return null;
        }

        var trash = Path.Combine(project, ".Cache", "Trash", Guid.NewGuid().ToString("N"),
            Path.GetFileName(absolutePath));
        return MoveTo(absolutePath, trash, isDirectory) ? trash : null;
    }

    /// <summary>Moves a file with its meta file, or a folder, to an exact path, keeping asset ids.</summary>
    /// <param name="sourcePath">The entry to move.</param>
    /// <param name="destinationPath">Its new full path; the parent folder is created when missing.</param>
    /// <param name="isDirectory">Whether the entry is a folder.</param>
    /// <returns>True when the entry moved.</returns>
    public bool MoveTo(string sourcePath, string destinationPath, bool isDirectory)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            MoveEntry(sourcePath, destinationPath, isDirectory);
            return true;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to move {Source} to {Destination}", sourcePath, destinationPath);
            return false;
        }
    }

    // ── CRUD ──────────────────────────────────────────────────────────────────

    /// <summary>Deletes a file or directory at <paramref name="absolutePath"/>.</summary>
    public bool Delete(string absolutePath)
    {
        try
        {
            if (Directory.Exists(absolutePath)) { Directory.Delete(absolutePath, recursive: true); return true; }
            if (File.Exists(absolutePath)) { File.Delete(absolutePath); return true; }
            return false;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to delete {Path}", absolutePath);
            return false;
        }
    }

    /// <summary>
    /// Renames a file or directory. Asset renames preserve the existing GUID.
    /// Returns the destination path on success, <see langword="null"/> on failure.
    /// </summary>
    public string? Rename(string absolutePath, bool isDirectory, string newName)
    {
        if (!TryNormalizeName(newName, isDirectory ? string.Empty : Path.GetExtension(absolutePath), out var name))
        {
            return null;
        }

        try
        {
            var parent = Path.GetDirectoryName(absolutePath);
            if (string.IsNullOrWhiteSpace(parent))
            {
                return null;
            }

            var dest = BuildRenameDestinationPath(parent, absolutePath, name, isDirectory);
            if (string.Equals(absolutePath, dest, StringComparison.Ordinal))
            {
                return dest;
            }

            MoveRenamed(absolutePath, dest, parent, isDirectory);

            return dest;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to rename {Path}", absolutePath);
            return null;
        }
    }

    void MoveRenamed(string source, string destination, string parent, bool isDirectory)
    {
        // Case-insensitive file systems need a temporary name for a change of letter case.
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) && PathExists(destination))
        {
            var temporary = Path.Combine(parent, $".rename-{Guid.NewGuid():N}{Path.GetExtension(destination)}");
            MoveEntry(source, temporary, isDirectory);
            MoveEntry(temporary, destination, isDirectory);
        }
        else
        {
            MoveEntry(source, destination, isDirectory);
        }
    }

    /// <summary>
    /// Updates the in-memory <see cref="Asset.RelativePath"/> after a rename.
    /// Call this after <see cref="Rename"/> succeeds for a file node.
    /// </summary>
    public void UpdateAssetRelativePath(Asset asset, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var projectDir = settingsService.Settings?.ProjectAbsoluteDir;
        if (!string.IsNullOrWhiteSpace(projectDir) && Path.IsPathRooted(destinationPath))
        {
            asset.RenameTo(Path.GetRelativePath(projectDir, destinationPath));
        }
        else
        {
            asset.RenameTo(destinationPath);
        }
    }

    /// <summary>Moves <paramref name="sourcePath"/> into <paramref name="targetDirectory"/>.</summary>
    public bool Move(string sourcePath, string targetDirectory, bool isDirectory)
    {
        try
        {
            var dest = GetUniquePath(targetDirectory, Path.GetFileName(sourcePath), isDirectory);
            if (string.Equals(sourcePath, dest, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (isDirectory)
            {
                Directory.Move(sourcePath, dest);
            }
            else
            {
                MoveAssetPreservingMetadata(sourcePath, dest);
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to move {Source} to {Target}", sourcePath, targetDirectory);
            return false;
        }
    }

    /// <summary>Duplicates a file or directory. Duplicated assets receive a new GUID.</summary>
    /// <returns>The copy's path, or null when it could not be made.</returns>
    public string? Duplicate(string sourcePath, string targetDirectory, bool isDirectory)
    {
        try
        {
            var dest = GetUniquePath(targetDirectory, Path.GetFileName(sourcePath), isDirectory);
            if (isDirectory)
            {
                DuplicateDirectory(sourcePath, dest);
            }
            else
            {
                DuplicateAssetWithNewMetadata(sourcePath, dest);
            }

            return dest;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to duplicate {Path}", sourcePath);
            return null;
        }
    }

    /// <summary>Creates a new empty folder.</summary>
    public bool CreateFolder(string targetDirectory, string folderName) =>
        CreateFolderAt(targetDirectory, folderName) is not null;

    internal string? CreateFolderAt(string targetDirectory, string folderName)
    {
        if (!TryNormalizeName(folderName, string.Empty, out var name))
        {
            return null;
        }

        try
        {
            var path = GetUniquePath(targetDirectory, name, isDirectory: true);
            Directory.CreateDirectory(path);
            return path;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to create folder in {Path}", targetDirectory);
            return null;
        }
    }

    /// <summary>Creates a new <c>.material</c> asset holding default PBR values.</summary>
    /// <param name="targetDirectory">Absolute path of the directory to create the material in.</param>
    /// <param name="materialName">Name for the new material.</param>
    /// <returns><c>true</c> when the material was written.</returns>
    public async Task<bool> CreateEmptyMaterialAsync(string targetDirectory, string materialName) =>
        await WriteEmptyMaterialAsync(targetDirectory, materialName).ConfigureAwait(false) is not null;

    internal async Task<string?> WriteEmptyMaterialAsync(string targetDirectory, string materialName)
    {
        if (!TryNormalizeName(materialName, materialExtension, out var name))
        {
            return null;
        }

        try
        {
            var path = GetUniquePath(targetDirectory, name, isDirectory: false);
            var material = new MaterialAsset { Id = Guid.NewGuid(), RelativePath = assetImporter.StoredPathOf(path) };

            // The content file and its meta carry the same id, so the importer adopts the asset
            // the watcher sees rather than minting a second id for it.
            await Serializer.SaveAsync(path, material).ConfigureAwait(false);
            await Serializer.SaveAsync($"{path}.meta", material).ConfigureAwait(false);
            return path;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to create material in {Path}", targetDirectory);
            return null;
        }
    }

    /// <summary>Creates a new serialized empty scene file.</summary>
    public async Task<bool> CreateEmptySceneAsync(string targetDirectory, string sceneName) =>
        await WriteEmptySceneAsync(targetDirectory, sceneName).ConfigureAwait(false) is not null;

    internal async Task<string?> WriteEmptySceneAsync(string targetDirectory, string sceneName)
    {
        if (!TryNormalizeName(sceneName, sceneExtension, out var name))
        {
            return null;
        }

        try
        {
            var path = GetUniquePath(targetDirectory, name, isDirectory: false);
            var fileName = Path.GetFileNameWithoutExtension(path);
            var root = new Node { Name = string.IsNullOrEmpty(fileName) ? defaultScene : fileName };
            await Serializer.SaveAsync(path, root).ConfigureAwait(false);
            return path;
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "Failed to create scene in {Path}", targetDirectory);
            return null;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Returns a path that does not yet exist, appending an index if needed.</summary>
    static string GetUniquePath(string directory, string requestedName, bool isDirectory)
    {
        var path = Path.Combine(directory, requestedName);
        if (!PathExists(path))
        {
            return path;
        }

        var stem = isDirectory ? requestedName : Path.GetFileNameWithoutExtension(requestedName);
        var ext = isDirectory ? string.Empty : Path.GetExtension(requestedName);
        var i = 1;
        string candidate;
        do { candidate = Path.Combine(directory, $"{stem} {i++}{ext}"); }
        while (PathExists(candidate));
        return candidate;
    }

    /// <summary>
    /// Validates and normalizes a user-supplied file/folder name,
    /// appending <paramref name="requiredExtension"/> if needed.
    /// </summary>
    public static bool TryNormalizeName(string input, string requiredExtension, out string normalized)
    {
        ArgumentNullException.ThrowIfNull(input);
        normalized = input.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        if (normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(requiredExtension)
            && !normalized.EndsWith(requiredExtension, StringComparison.OrdinalIgnoreCase))
        {
            normalized += requiredExtension;
        }

        return true;
    }

    static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    static string BuildRenameDestinationPath(string parent, string src, string name, bool isDir)
    {
        var target = Path.Combine(parent, name);
        if (string.Equals(src, target, StringComparison.OrdinalIgnoreCase))
        {
            return target;
        }

        if (!PathExists(target))
        {
            return target;
        }

        return GetUniquePath(parent, name, isDir);
    }

    // ── Inner types ───────────────────────────────────────────────────────────

    sealed record ClipboardEntry(string SourcePath, ClipboardOp Op);
    enum ClipboardOp { Copy, Cut }
}
