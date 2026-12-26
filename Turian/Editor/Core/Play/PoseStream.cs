using System.Buffers;

namespace Turian.Editor.Core.Play;

/// <summary>
/// The light companion of <see cref="SceneMirror"/> for motion, holding only what changed since the previous capture:
/// a message is the byte length of its transform records, those records, then one record per morphed mesh.
/// </summary>
public sealed class PoseStream
{
    /// <summary>Bytes of one record: the id, then position, orientation and scale as ten floats.</summary>
    public const int RecordLength = 16 + 10 * sizeof(float);

    /// <summary>Largest message; what does not fit travels with the next capture.</summary>
    public const int MaximumLength = 65_536 * RecordLength;

    /// <summary>Most morph weights one record holds; a mesh with more is left to the scene sync.</summary>
    public const int MaximumWeights = 1024;

    const int MorphHeader = 16 + sizeof(ushort);

    readonly ConditionalWeakTable<Node, StrongBox<Transform>> sent = [];
    readonly ConditionalWeakTable<SkinnedModelComponent, float[]> weighed = [];
    readonly ArrayBufferWriter<byte> buffer = new();
    readonly List<SkinnedModelComponent> morphed = [];

    /// <summary>The message of what changed, empty when nothing did; valid until the next call.</summary>
    /// <param name="root">The hierarchy to watch.</param>
    public ReadOnlyMemory<byte> Capture(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        buffer.ResetWrittenCount();
        morphed.Clear();
        // The transform length is filled in once the records are written.
        buffer.GetSpan(sizeof(int))[..sizeof(int)].Clear();
        buffer.Advance(sizeof(int));
        Visit(root);
        var transforms = buffer.WrittenCount - sizeof(int);
        foreach (var component in morphed)
        {
            Write(component);
        }

        if (buffer.WrittenCount == sizeof(int))
        {
            return default;
        }

        var message = MemoryMarshal.AsMemory(buffer.WrittenMemory);
        BinaryPrimitives.WriteInt32LittleEndian(message.Span, transforms);
        return message;
    }

    /// <summary>Splits a message into its two runs of records; false when a length does not add up.</summary>
    /// <param name="message">A whole message.</param>
    /// <param name="transforms">Records of <see cref="RecordLength"/> bytes, for <see cref="TryRead"/>.</param>
    /// <param name="morphs">Records for <see cref="TryReadWeights"/>.</param>
    public static bool TrySplit(ReadOnlySpan<byte> message, out ReadOnlySpan<byte> transforms,
        out ReadOnlySpan<byte> morphs)
    {
        transforms = morphs = default;
        if (message.IsEmpty)
        {
            return true;
        }

        if (message.Length is < sizeof(int) or > MaximumLength)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(message);
        if (!IsTransformRun(length, message.Length - sizeof(int)))
        {
            return false;
        }

        transforms = message.Slice(sizeof(int), length);
        morphs = message[(sizeof(int) + length)..];
        return true;
    }

    static bool IsTransformRun(int length, int available) =>
        length >= 0 && length <= available && length % RecordLength == 0;

    /// <summary>Takes the next morph record off <paramref name="morphs"/>; false when none or a broken one is left.</summary>
    /// <param name="morphs">The morph records not read yet.</param>
    /// <param name="id">The <see cref="SkinnedModelComponent"/>.</param>
    /// <param name="weights">Its weights as little-endian floats.</param>
    public static bool TryReadWeights(ref ReadOnlySpan<byte> morphs, out Guid id, out ReadOnlySpan<byte> weights)
    {
        id = default;
        weights = default;
        if (morphs.Length < MorphHeader)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(morphs[16..]);
        var length = MorphHeader + count * sizeof(float);
        if (count > MaximumWeights || length > morphs.Length)
        {
            return false;
        }

        id = new Guid(morphs[..16]);
        weights = morphs[MorphHeader..length];
        morphs = morphs[length..];
        return true;
    }

    /// <summary>Whether every length in a message adds up.</summary>
    /// <param name="message">A whole message.</param>
    public static bool IsValid(ReadOnlySpan<byte> message)
    {
        if (!TrySplit(message, out _, out var morphs))
        {
            return false;
        }

        while (TryReadWeights(ref morphs, out _, out _))
        {
        }

        return morphs.IsEmpty;
    }

    /// <summary>Reads one record of a message; false for a transform that is not finite.</summary>
    /// <param name="record">Exactly <see cref="RecordLength"/> bytes.</param>
    /// <param name="id">The node.</param>
    /// <param name="transform">Its local transform.</param>
    public static bool TryRead(ReadOnlySpan<byte> record, out Guid id, out Transform transform)
    {
        id = new Guid(record[..16]);
        Span<float> v = stackalloc float[10];
        var finite = true;
        for (var i = 0; i < v.Length; i++)
        {
            v[i] = BinaryPrimitives.ReadSingleLittleEndian(record[(16 + i * sizeof(float))..]);
            finite &= float.IsFinite(v[i]);
        }

        transform = new Transform
        {
            Position = new(v[0], v[1], v[2]),
            Orientation = new(v[3], v[4], v[5], v[6]),
            Scale = new(v[7], v[8], v[9]),
        };
        return finite;
    }

    /// <summary>
    /// Takes out of a <see cref="SceneMirror.Diff"/> patch the transform parts and morph weights that only repeat what
    /// the game streamed, so that an edit of the mirror never sends a moving object back to where it was.
    /// </summary>
    /// <param name="patch">The edits.</param>
    /// <param name="streamed">The last transform the game gave each node.</param>
    /// <param name="weights">The last morph weights the game gave each component.</param>
    /// <returns>The patch, or null when nothing else is left.</returns>
    public static JsonObject? WithoutStreamed(JsonObject? patch, IReadOnlyDictionary<Guid, Transform> streamed,
        IReadOnlyDictionary<Guid, float[]>? weights = null)
    {
        foreach (var (key, node) in patch?.ToList() ?? [])
        {
            var id = Guid.Parse(key);
            var edited = node!.AsObject();
            RemoveStreamedWeights(edited, id, weights);
            RemoveStreamedParts(edited, id, streamed);
            if (edited.Count == 0)
            {
                patch!.Remove(key);
            }
        }

        return patch is { Count: > 0 } ? patch : null;
    }

    static void RemoveStreamedWeights(JsonObject node, Guid id, IReadOnlyDictionary<Guid, float[]>? weights)
    {
        const string morphs = nameof(SkinnedModelComponent.MorphWeights);
        if (node[morphs] is { } edited && weights?.GetValueOrDefault(id) is { } held
            && JsonNode.DeepEquals(edited, JsonSerializer.SerializeToNode(held, Serializer.JsonOptions)))
        {
            node.Remove(morphs);
        }
    }

    static void RemoveStreamedParts(JsonObject node, Guid id, IReadOnlyDictionary<Guid, Transform> streamed)
    {
        const string name = "+" + nameof(Node.Transform);
        if (node[name] is not JsonObject parts || !streamed.TryGetValue(id, out var pose))
        {
            return;
        }

        var game = JsonSerializer.SerializeToNode(pose, Serializer.JsonOptions)!.AsObject();
        foreach (var part in parts.Select(static part => part.Key).ToList())
        {
            if (JsonNode.DeepEquals(parts[part], game[part]))
            {
                parts.Remove(part);
            }
        }

        if (parts.Count == 0)
        {
            node.Remove(name);
        }
    }

    void Visit(Node node)
    {
        var current = node.Transform;
        var known = sent.TryGetValue(node, out var last);
        if ((!known || !last!.Value.Equals(current)) && buffer.WrittenCount < MaximumLength)
        {
            Write(node.Id, current);
            if (known)
            {
                last!.Value = current;
            }
            else
            {
                sent.Add(node, new StrongBox<Transform>(current));
            }
        }

        for (var i = 0; i < node.Components.Count; i++)
        {
            if (node.Components[i] is SkinnedModelComponent component)
            {
                morphed.Add(component);
            }
        }

        for (var i = 0; i < node.Children.Count; i++)
        {
            Visit(node.Children[i]);
        }
    }

    void Write(SkinnedModelComponent component)
    {
        var weights = CollectionsMarshal.AsSpan(component.MorphWeights);
        var known = weighed.TryGetValue(component, out var last);
        var length = MorphHeader + weights.Length * sizeof(float);
        if (weights.Length > MaximumWeights || (known ? weights.SequenceEqual(last) : weights.IsEmpty)
            || buffer.WrittenCount + length > MaximumLength)
        {
            return;
        }

        var record = buffer.GetSpan(length);
        component.Id.TryWriteBytes(record);
        BinaryPrimitives.WriteUInt16LittleEndian(record[16..], (ushort)weights.Length);
        for (var i = 0; i < weights.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(record[(MorphHeader + i * sizeof(float))..], weights[i]);
        }

        buffer.Advance(length);
        if (known && last!.Length == weights.Length)
        {
            weights.CopyTo(last);
        }
        else
        {
            weighed.AddOrUpdate(component, weights.ToArray());
        }
    }

    void Write(Guid id, in Transform transform)
    {
        var record = buffer.GetSpan(RecordLength);
        id.TryWriteBytes(record);
        var (p, o, s) = (transform.Position, transform.Orientation, transform.Scale);
        ReadOnlySpan<float> values = [p.X, p.Y, p.Z, o.X, o.Y, o.Z, o.W, s.X, s.Y, s.Z];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(record[(16 + i * sizeof(float))..], values[i]);
        }

        buffer.Advance(RecordLength);
    }
}
