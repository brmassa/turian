namespace Turian.Editor.Core;

static class TextureAssetFormatExtensions
{
    static readonly Dictionary<string, TextureAssetFormat> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = TextureAssetFormat.Png,
        [".jpg"] = TextureAssetFormat.Jpeg,
        [".jpeg"] = TextureAssetFormat.Jpeg,
        [".tga"] = TextureAssetFormat.Tga,
        [".bmp"] = TextureAssetFormat.Bmp,
        [".gif"] = TextureAssetFormat.Gif,
        [".webp"] = TextureAssetFormat.Webp,
        [".dds"] = TextureAssetFormat.Dds,
        [".hdr"] = TextureAssetFormat.Hdr
    };

    public static TextureAssetFormat FromFilePath(string filePath) =>
        Formats.GetValueOrDefault(Path.GetExtension(filePath), TextureAssetFormat.Unknown);
}
