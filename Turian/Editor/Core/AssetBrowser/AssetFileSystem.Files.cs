namespace Turian.Editor.Core;

public sealed partial class AssetFileSystem
{
    void MoveAssetPreservingMetadata(string src, string dest)
    {
        var srcMeta = $"{src}.meta";
        var destMeta = $"{dest}.meta";
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Move(src, dest);
        if (File.Exists(srcMeta))
        {
            File.Move(srcMeta, destMeta);
            UpdateMetaRelativePath(destMeta, dest);
        }
    }

    void RenameAssetPreservingMetadata(string src, string dest)
        => MoveAssetPreservingMetadata(src, dest);

    void MoveEntry(string src, string dest, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.Move(src, dest);
        }
        else
        {
            RenameAssetPreservingMetadata(src, dest);
        }

        PathMoved?.Invoke(src, dest);
    }

    // The copy is the project's own: writable even when the source is a read-only brick file, with the source's
    // import settings under a new asset id that is also rewritten inside the copy's own payload.
    void DuplicateAssetWithNewMetadata(string src, string dest, List<(string Path, Guid Old, Guid New)>? copied = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src, dest, overwrite: false);
        File.SetAttributes(dest, FileAttributes.Normal);

        if (!TryCloneMeta($"{src}.meta", dest, copied))
        {
            RebuildMetaFileWithNewGuid(dest);
        }
    }

    bool TryCloneMeta(string sourceMeta, string dest, List<(string Path, Guid Old, Guid New)>? copied)
    {
        if (!File.Exists(sourceMeta))
        {
            return false;
        }

        var text = File.ReadAllText(sourceMeta);
        if (!Guid.TryParse(JsonNode.Parse(text)?["Id"]?.GetValue<string>(), out var oldId))
        {
            return false;
        }

        var newId = Guid.NewGuid();
        copied?.Add((dest, oldId, newId));
        var destMeta = $"{dest}.meta";
        File.WriteAllText(destMeta, text.Replace(oldId.ToString(), newId.ToString(), StringComparison.OrdinalIgnoreCase));
        BrickAssetCopy.ReplaceId(dest, oldId, newId);
        UpdateMetaRelativePath(destMeta, dest);
        return true;
    }

    // Assets copied together point at each other's copies, so a copied prefab keeps using the copied material.
    void DuplicateDirectory(string src, string dest)
    {
        var copied = new List<(string Path, Guid Old, Guid New)>();
        DuplicateDirectory(src, dest, copied);

        var ids = copied.Select(static c => (c.Old, c.New)).ToList();
        foreach (var (path, _, _) in copied)
        {
            BrickAssetCopy.ReplaceIds(path, ids);
        }
    }

    void DuplicateDirectory(string src, string dest, List<(string Path, Guid Old, Guid New)> copied)
    {
        Directory.CreateDirectory(dest);
        foreach (var sub in Directory.GetDirectories(src).Where(static d => !Path.GetFileName(d).EndsWith('~')))
        {
            DuplicateDirectory(sub, Path.Combine(dest, Path.GetFileName(sub)), copied);
        }

        foreach (var file in Directory.GetFiles(src))
        {
            if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destFile = Path.Combine(dest, Path.GetFileName(file));
            DuplicateAssetWithNewMetadata(file, destFile, copied);
        }
    }

    void RebuildMetaFileWithNewGuid(string assetPath)
    {
        var metaPath = $"{assetPath}.meta";
        if (File.Exists(metaPath))
        {
            File.Delete(metaPath);
        }

        var asset = CreateAssetMetadata(assetPath);
        asset.Id = Guid.NewGuid();
        asset.RelativePath = assetPath;
        File.WriteAllText(metaPath, assetImporter.SerializeMetaFile(asset, assetPath));
    }

    Asset CreateAssetMetadata(string assetPath)
    {
        var method = assetImporter.GetType()
            .GetMethod("CreateAssetMetadata", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("CreateAssetMetadata not found on AssetImporter.");
        return method.Invoke(assetImporter, [assetPath]) as Asset
            ?? throw new InvalidOperationException("CreateAssetMetadata returned null.");
    }

    void UpdateMetaRelativePath(string metaPath, string assetPath)
    {
        var asset = Serializer.Load<Asset>(metaPath);
        if (asset is null)
        {
            return;
        }

        asset.RelativePath = assetPath;
        File.WriteAllText(metaPath, assetImporter.SerializeMetaFile(asset, assetPath));
    }
}
