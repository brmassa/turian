namespace Turian.Editor.Core;

public sealed partial class AssetFileSystem
{
    /// <summary>
    /// Scans <paramref name="rootPath"/> and builds a flat-ish description
    /// as <see cref="AssetEntry"/> records. Consumers map these to their own
    /// node/view types.
    /// </summary>
    public IReadOnlyList<AssetEntry> ScanDirectory(string rootPath)
    {
        var result = new List<AssetEntry>();
        if (!Directory.Exists(rootPath))
        {
            return result;
        }

        ScanRecursive(new DirectoryInfo(rootPath), result, parentPath: null);
        return result;
    }

    static void ScanRecursive(DirectoryInfo dir, List<AssetEntry> result, string? parentPath)
    {
        try
        {
            foreach (var sub in dir.GetDirectories())
            {
                result.Add(new AssetEntry(sub.FullName, IsDirectory: true, AssetMetadata: null, ParentPath: parentPath));
                ScanRecursive(sub, result, sub.FullName);
            }
            foreach (var file in dir.GetFiles())
            {
                if (MetaEntry(file, parentPath) is { } entry)
                {
                    result.Add(entry);
                }
            }

            foreach (var file in dir.GetFiles("*.cs"))
            {
                if (!File.Exists($"{file.FullName}.meta"))
                {
                    result.Add(new AssetEntry(file.FullName, IsDirectory: false, AssetMetadata: null,
                        ParentPath: parentPath));
                }
            }
        }
        catch (Exception ex) { Log.Logger.LogError(ex, "Error scanning {Path}", dir.FullName); }
    }

    // The asset a meta file describes, or null for other files and metas without their asset.
    static AssetEntry? MetaEntry(FileInfo file, string? parentPath)
    {
        if (!file.Name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var assetPath = file.FullName[..^".meta".Length];
        return File.Exists(assetPath)
            ? new AssetEntry(assetPath, IsDirectory: false, AssetMetadata: LoadMeta(file.FullName),
                ParentPath: parentPath)
            : null;
    }

    static Asset? LoadMeta(string path)
    {
        try
        {
            return Asset.Load(path);
        }
        catch (Exception ex) when (AssetImporter.IsUnavailableType(ex))
        {
            // The importer reports the missing type, once.
            Log.Logger.LogDebug("The type of meta {Path} is not loaded", path);
        }
        catch (Exception ex) { Log.Logger.LogWarning(ex, "Skipping malformed meta {Path}", path); }

        return null;
    }

}
