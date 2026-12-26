namespace Turian.Editor.Core;

/// <summary>
/// Cooks a Radiance image into half-float RGBA with a full mip chain, so the runtime uploads linear HDR radiance
/// without generating or converting anything.
/// </summary>
static class HdrTextureCook
{
    // The largest finite half.
    const float maxHalf = 65504f;
    const int minWidth = 8;

    internal static Ktx2Texture Bake(byte[] source, int maxResolution)
    {
        var image = ImageResultFloat.FromMemory(source, ColorComponents.RedGreenBlueAlpha);

        // StbImageSharp fills only the first row of narrower images and leaves the rest as uninitialized memory.
        if (image.Width < minWidth && image.Height > 1)
        {
            throw new InvalidDataException($"Radiance images narrower than {minWidth} pixels are not supported");
        }

        var texels = image.Data;
        for (var i = 0; i < texels.Length; i++)
        {
            texels[i] = texels[i] > 0f ? Math.Min(texels[i], maxHalf) : 0f; // NaN fails the comparison
        }

        var (width, height) = (image.Width, image.Height);
        while (maxResolution > 0 && Math.Max(width, height) > maxResolution)
        {
            (texels, width, height) = Halve(texels, width, height);
        }

        var levels = new List<ReadOnlyMemory<byte>> { ToHalfBytes(texels) };
        var (baseWidth, baseHeight) = (width, height);
        while (width > 1 || height > 1)
        {
            (texels, width, height) = Halve(texels, width, height);
            levels.Add(ToHalfBytes(texels));
        }

        return new Ktx2Texture
        {
            Format = TextureFormats.Rgba16Float,
            Width = (uint)baseWidth,
            Height = (uint)baseHeight,
            Levels = levels,
        };
    }

    // Box filter onto the next mip size; an odd edge widens some boxes so that every source texel contributes.
    static (float[] Texels, int Width, int Height) Halve(float[] source, int width, int height)
    {
        var (halfWidth, halfHeight) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
        var result = new float[halfWidth * halfHeight * 4];
        Span<float> sum = stackalloc float[4];
        for (var y = 0; y < halfHeight; y++)
        {
            var (top, bottom) = (y * height / halfHeight, (y + 1) * height / halfHeight);
            for (var x = 0; x < halfWidth; x++)
            {
                var (left, right) = (x * width / halfWidth, (x + 1) * width / halfWidth);
                sum.Clear();
                for (var sourceY = top; sourceY < bottom; sourceY++)
                {
                    for (var sourceX = left; sourceX < right; sourceX++)
                    {
                        for (var c = 0; c < 4; c++)
                        {
                            sum[c] += source[(((sourceY * width) + sourceX) * 4) + c];
                        }
                    }
                }

                var count = (bottom - top) * (right - left);
                for (var c = 0; c < 4; c++)
                {
                    result[(((y * halfWidth) + x) * 4) + c] = sum[c] / count;
                }
            }
        }

        return (result, halfWidth, halfHeight);
    }

    static byte[] ToHalfBytes(float[] texels)
    {
        var bytes = new byte[texels.Length * sizeof(ushort)];
        for (var i = 0; i < texels.Length; i++)
        {
            BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(i * sizeof(ushort)), (Half)texels[i]);
        }

        return bytes;
    }
}
