namespace Turian.Editor.Core;

/// <summary>Reads the numbers of a glTF file's accessors, which animations and skins are stored in.</summary>
sealed class GltfData
{
    readonly JsonElement root;
    readonly string filePath;
    readonly Dictionary<int, byte[]> buffers = [];

    public GltfData(string filePath, JsonElement root)
    {
        this.filePath = filePath;
        this.root = root;
    }

    /// <summary>Gets every component of an accessor as floats, normalized integers scaled to their range.</summary>
    public float[] Floats(int accessorIndex)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        // shortcut: sparse accessors are rejected, read them when an exporter writes sparse animation data.
        if (accessor.TryGetProperty("sparse", out _))
        {
            throw new NotSupportedException("Sparse glTF animation accessors are not supported.");
        }

        var type = accessor.GetProperty("componentType").GetInt32();
        var components = Components(accessor.GetProperty("type").GetString());
        var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        var buffer = Buffer(view.GetProperty("buffer").GetInt32());
        var offset = Integer(view, "byteOffset", 0) + Integer(accessor, "byteOffset", 0);
        var stride = Integer(view, "byteStride", components * size);
        var result = new float[accessor.GetProperty("count").GetInt32() * components];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Decode(buffer.AsSpan(offset + (i / components * stride) + (i % components * size), size), type);
        }

        return result;
    }

    static int Components(string? type) => type switch
    {
        "SCALAR" => 1,
        "VEC3" => 3,
        "VEC4" => 4,
        "MAT4" => 16,
        _ => throw new InvalidDataException("Unsupported glTF animation accessor type."),
    };

    static float Decode(ReadOnlySpan<byte> bytes, int type) => type switch
    {
        5120 => Math.Max((sbyte)bytes[0] / 127f, -1f),
        5121 => bytes[0] / 255f,
        5122 => Math.Max(BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32767f, -1f),
        5123 => BinaryPrimitives.ReadUInt16LittleEndian(bytes) / 65535f,
        5126 => BinaryPrimitives.ReadSingleLittleEndian(bytes),
        _ => throw new InvalidDataException("Unsupported glTF animation component type."),
    };

    static int Integer(JsonElement element, string property, int fallback) =>
        element.TryGetProperty(property, out var value) ? value.GetInt32() : fallback;

    byte[] Buffer(int index)
    {
        if (buffers.TryGetValue(index, out var bytes))
        {
            return bytes;
        }

        var description = root.GetProperty("buffers")[index];
        var uri = description.TryGetProperty("uri", out var value) ? value.GetString() : null;
        if (uri is null)
        {
            bytes = BinaryChunk();
        }
        else if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            bytes = Convert.FromBase64String(uri[(uri.IndexOf(',', StringComparison.Ordinal) + 1)..]);
        }
        else
        {
            bytes = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(filePath)!, Uri.UnescapeDataString(uri)));
        }

        return buffers[index] = bytes;
    }

    // The chunk after the JSON one in a GLB container.
    byte[] BinaryChunk()
    {
        var data = File.ReadAllBytes(filePath);
        var start = 20 + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
        return data.AsSpan(start + 8, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start))).ToArray();
    }
}
