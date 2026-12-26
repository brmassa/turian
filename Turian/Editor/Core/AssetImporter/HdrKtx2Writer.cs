namespace Turian.Editor.Core;

/// <summary>
/// Writes a half-float RGBA texture as a KTX2 container, which <see cref="Ktx2Writer"/> cannot because it has no data
/// format descriptor for the format.
/// </summary>
// shortcut: only R16G16B16A16Sfloat, drop this once MASS4.Ktx2 ships that descriptor.
static class HdrKtx2Writer
{
    const int texelBytes = 8;
    const int descriptorLength = 92;

    internal static void Save(string path, Ktx2Texture texture)
    {
        var levelCount = texture.Levels.Count;
        var descriptorOffset = Ktx2Reader.HeaderLength + (levelCount * Ktx2Reader.LevelEntryLength);
        var head = new byte[descriptorOffset + descriptorLength];
        var span = head.AsSpan();
        Ktx2Reader.Identifier.CopyTo(span);
        Write(span, 12, (uint)texture.Format);
        Write(span, 16, sizeof(ushort)); // type size
        Write(span, 20, texture.Width);
        Write(span, 24, texture.Height);
        Write(span, 36, 1); // faces
        Write(span, 40, (uint)levelCount);
        Write(span, 48, (uint)descriptorOffset);
        Write(span, 52, descriptorLength);
        WriteDescriptor(span[descriptorOffset..]);

        // Levels are stored smallest first, each aligned to the texel size.
        var offset = (head.Length + texelBytes - 1) / texelBytes * texelBytes;
        var padding = offset - head.Length;
        for (var level = levelCount - 1; level >= 0; level--)
        {
            var entry = span[(Ktx2Reader.HeaderLength + (level * Ktx2Reader.LevelEntryLength))..];
            var length = (ulong)texture.Levels[level].Length;
            BinaryPrimitives.WriteUInt64LittleEndian(entry, (ulong)offset);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], length);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], length);
            offset += texture.Levels[level].Length;
        }

        using var stream = File.Create(path);
        stream.Write(head);
        stream.Write(new byte[padding]);
        for (var level = levelCount - 1; level >= 0; level--)
        {
            stream.Write(texture.Levels[level].Span);
        }
    }

    // Khronos basic descriptor: linear RGBSDA, BT.709, four signed float 16-bit samples ranging -1 to 1.
    static void WriteDescriptor(Span<byte> descriptor)
    {
        Write(descriptor, 0, descriptorLength);
        Write(descriptor, 8, 2u | ((descriptorLength - 4u) << 16));
        Write(descriptor, 12, 1u | (1u << 8) | (1u << 16));
        Write(descriptor, 20, texelBytes);
        ReadOnlySpan<byte> channels = [0, 1, 2, 15];
        for (var index = 0; index < channels.Length; index++)
        {
            var sample = 28 + (index * 16);
            Write(descriptor, sample, (uint)(index * 16) | (15u << 16) | ((uint)(channels[index] | 0xC0) << 24));
            Write(descriptor, sample + 8, BitConverter.SingleToUInt32Bits(-1f));
            Write(descriptor, sample + 12, BitConverter.SingleToUInt32Bits(1f));
        }
    }

    static void Write(Span<byte> data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
}
