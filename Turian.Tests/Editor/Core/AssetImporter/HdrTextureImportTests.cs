namespace Turian.Tests;

/// <summary>Tests for importing Radiance .hdr images as half-float textures.</summary>
public sealed class HdrTextureImportTests : IDisposable
{
    readonly TextureAssetImporter importer = new();
    readonly string directory = Path.Combine(Path.GetTempPath(), $"turian-hdr-import-{Guid.NewGuid():N}");

    /// <summary>Creates a throwaway directory.</summary>
    public HdrTextureImportTests() => Directory.CreateDirectory(directory);

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(directory, recursive: true);

    // Flat (uncompressed) RGBE rows, each texel chosen by its position. Exponent 136 makes the value the mantissa.
    static byte[] Hdr(int width, int height, Func<int, int, (byte R, byte G, byte B, byte E)> texel) =>
    [
        .. Encoding.ASCII.GetBytes($"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n"),
        .. Enumerable.Range(0, width * height).SelectMany(i =>
        {
            var (r, g, b, e) = texel(i % width, i / width);
            return new[] { r, g, b, e };
        }),
    ];

    Ktx2Texture Import(byte[] file, int maxResolution = 0)
    {
        var path = Path.Combine(directory, "sky.hdr");
        File.WriteAllBytes(path, file);
        var asset = Assert.IsType<TextureAsset>(importer.CreateAsset(path));
        Assert.False(asset.IsSrgb);
        asset.ImportSettings.MaxResolution = maxResolution;
        var artifacts = importer.ImportToCache(asset, path, directory);
        return Ktx2Reader.Load(Path.Combine(directory, artifacts[0]));
    }

    static float[] Floats(ReadOnlyMemory<byte> level)
    {
        var values = new float[level.Length / 2];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = (float)BinaryPrimitives.ReadHalfLittleEndian(level.Span[(i * 2)..]);
        }

        return values;
    }

    /// <summary>Radiance above 1 survives, and every mip averages in float.</summary>
    [Fact]
    public void Import_KeepsRadianceAndBuildsTheMipChain()
    {
        var texture = Import(Hdr(8, 2, static (x, y) => (200, (byte)(y * 100), 0, 136)));

        Assert.Equal(TextureFormats.Rgba16Float, texture.Format);
        Assert.Equal((8u, 2u), (texture.Width, texture.Height));
        Assert.Equal(4, texture.Levels.Count);
        Assert.Equal([200f, 100f, 0f, 1f], Floats(texture.Levels[0])[^4..]);
        Assert.Equal([200f, 50f, 0f, 1f], Floats(texture.Levels[^1]));
        Assert.Equal(TextureFormats.LevelSizeBytes(texture.Format, 8, 2), (uint)texture.Levels[0].Length);
    }

    /// <summary>The size cap box filters the image down, odd extents included.</summary>
    [Fact]
    public void Import_DownscalesToTheMaximumResolution()
    {
        var texture = Import(Hdr(9, 1, static (x, _) => ((byte)(10 * (x + 1)), 0, 0, 136)), maxResolution: 4);

        Assert.Equal((4u, 1u), (texture.Width, texture.Height));
        Assert.Equal(3, texture.Levels.Count);
        Assert.Equal([15f, 35f, 55f, 80f], Floats(texture.Levels[0]).Where(static (_, i) => i % 4 == 0));
    }

    /// <summary>Values beyond the half range are clamped rather than becoming infinity.</summary>
    [Fact]
    public void Import_ClampsToTheHalfRange()
    {
        var texture = Import(Hdr(1, 1, static (_, _) => (255, 0, 0, 160)));

        Assert.Equal([65504f, 0f, 0f, 1f], Floats(texture.Levels[0]));
    }

    /// <summary>Narrow multi-row files, which the decoder corrupts, fail loudly.</summary>
    [Fact]
    public void Import_RejectsImagesTheDecoderCannotRead() =>
        Assert.Throws<InvalidDataException>(() => Import(Hdr(2, 2, static (_, _) => (1, 1, 1, 136))));

    /// <summary>The thumbnail decoder shows an HDR file tone clamped to 8 bits.</summary>
    [Fact]
    public void Thumbnail_DecodesHdr()
    {
        var image = RasterImage.Decode(Hdr(8, 1, static (_, _) => (200, 0, 0, 136)));

        Assert.NotNull(image);
        Assert.Equal([0, 0, 255, 255], image.Pixels[..4]);
    }
}
