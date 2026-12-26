namespace Turian.Engine.Core;

public partial class AnimationClipAsset
{
    const uint magic = 0x4D4E4154; // "TANM"
    const int formatVersion = 2;
    const int trackSize = 18;
    const int morphTrackSize = 17; // with an empty name

    /// <summary>
    /// Gets or sets the skeleton the tracks were authored for, used instead of resolving <see cref="Skeleton"/>.
    /// Never serialized; for clips made in code.
    /// </summary>
    [JsonIgnore, Hide]
    public SkeletonAsset? SkeletonInstance { get; set; }

    /// <summary>
    /// Reads the clip registered under <paramref name="assetId"/>. The instance is shared between callers and must
    /// not be changed.
    /// </summary>
    /// <param name="database">The asset database the clip is registered in.</param>
    /// <param name="assetId">Identifier of the clip child asset.</param>
    /// <returns>The clip, or <c>null</c> when it cannot be resolved.</returns>
    public static AnimationClipAsset? Resolve(AssetDatabase database, Guid assetId)
    {
        ArgumentNullException.ThrowIfNull(database);
        return AnimationAssetCache.Of(database).Resolve(database, assetId, Read);
    }

    /// <summary>Writes the clip in its binary form.</summary>
    /// <param name="stream">The stream to write to; left open.</param>
    public void Write(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(magic);
        writer.Write(formatVersion);
        var name = Encoding.UTF8.GetBytes(Name);
        writer.Write(name.Length);
        writer.Write(name);
        writer.Write(Duration);
        writer.Write((Skeleton?.AssetId ?? Guid.Empty).ToByteArray());
        writer.Write(Tracks.Length);
        writer.Write(Times.Length);
        writer.Write(Values.Length);
        foreach (var track in Tracks)
        {
            writer.Write(track.Node);
            writer.Write((byte)track.Target);
            writer.Write((byte)track.Interpolation);
            writer.Write(track.KeyCount);
            writer.Write(track.TimeStart);
            writer.Write(track.ValueStart);
        }

        writer.Write(MorphTracks.Length);
        foreach (var track in MorphTracks)
        {
            writer.Write(track.Node);
            var target = Encoding.UTF8.GetBytes(track.Target);
            writer.Write(target.Length);
            writer.Write(target);
            writer.Write((byte)track.Interpolation);
            writer.Write(track.KeyCount);
            writer.Write(track.TimeStart);
            writer.Write(track.ValueStart);
        }

        WriteFloats(writer, Times);
        WriteFloats(writer, Values);
    }

    /// <summary>Reads a clip written by <see cref="Write"/>.</summary>
    /// <param name="stream">The stream holding exactly one clip; left open.</param>
    /// <returns>The clip.</returns>
    /// <exception cref="InvalidDataException">The data is not a clip or is inconsistent.</exception>
    public static AnimationClipAsset Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        // Buffering first bounds every count by the bytes that really exist.
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        using var reader = new BinaryReader(buffer, Encoding.UTF8);
        try
        {
            if (reader.ReadUInt32() != magic || reader.ReadInt32() != formatVersion)
            {
                throw new InvalidDataException("Not an animation clip of a supported version.");
            }

            var clip = new AnimationClipAsset
            {
                Name = Encoding.UTF8.GetString(reader.ReadBytes(ReadCount(reader, 1))),
                Duration = reader.ReadSingle(),
            };
            var skeleton = new Guid(reader.ReadBytes(16));
            clip.Skeleton = skeleton == Guid.Empty ? null : new AssetReference<SkeletonAsset>(skeleton);
            var trackCount = ReadCount(reader, trackSize);
            var timeCount = ReadCount(reader, sizeof(float));
            var valueCount = ReadCount(reader, sizeof(float));
            var tracks = new AnimationTrack[ReadFits(reader, trackCount, trackSize)];
            for (var i = 0; i < tracks.Length; i++)
            {
                tracks[i] = new AnimationTrack(reader.ReadInt32(), (AnimationTarget)reader.ReadByte(),
                    (AnimationInterpolation)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(),
                    reader.ReadInt32());
            }

            clip.Tracks = tracks;
            var morphTracks = new MorphTrack[ReadCount(reader, morphTrackSize)];
            for (var i = 0; i < morphTracks.Length; i++)
            {
                morphTracks[i] = new MorphTrack(reader.ReadInt32(),
                    Encoding.UTF8.GetString(reader.ReadBytes(ReadCount(reader, 1))),
                    (AnimationInterpolation)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(),
                    reader.ReadInt32());
            }

            clip.MorphTracks = morphTracks;
            clip.Times = ReadFloats(reader, timeCount);
            clip.Values = ReadFloats(reader, valueCount);
            clip.Validate();
            return clip;
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException)
        {
            throw new InvalidDataException("The animation clip is truncated.", ex);
        }
    }

    static int ReadCount(BinaryReader reader, int elementSize) => ReadFits(reader, reader.ReadInt32(), elementSize);

    static int ReadFits(BinaryReader reader, int count, int elementSize)
    {
        var remaining = reader.BaseStream.Length - reader.BaseStream.Position;
        return count >= 0 && (long)count * elementSize <= remaining
            ? count
            : throw new InvalidDataException("The animation clip declares more data than it holds.");
    }

    static void WriteFloats(BinaryWriter writer, float[] values)
    {
        if (BitConverter.IsLittleEndian)
        {
            writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
            return;
        }

        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    static float[] ReadFloats(BinaryReader reader, int count)
    {
        var values = new float[ReadFits(reader, count, sizeof(float))];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
        if (!BitConverter.IsLittleEndian)
        {
            var bits = MemoryMarshal.Cast<float, uint>(values.AsSpan());
            BinaryPrimitives.ReverseEndianness(bits, bits);
        }

        return values;
    }

    void Validate()
    {
        if (!float.IsFinite(Duration) || Duration < 0)
        {
            throw new InvalidDataException("The animation clip's duration is invalid.");
        }

        foreach (var track in Tracks)
        {
            if (track.Target > AnimationTarget.Scale)
            {
                throw new InvalidDataException("An animation track is out of range.");
            }

            ValidateKeys(track.Node, track.Target == AnimationTarget.Orientation ? 4 : 3, track.Interpolation,
                track.KeyCount, track.TimeStart, track.ValueStart);
        }

        foreach (var track in MorphTracks)
        {
            ValidateKeys(track.Node, 1, track.Interpolation, track.KeyCount, track.TimeStart, track.ValueStart);
        }
    }

    void ValidateKeys(int node, long width, AnimationInterpolation interpolation, int keyCount, int timeStart,
        int valueStart)
    {
        var perKey = interpolation == AnimationInterpolation.CubicSpline ? width * 3 : width;
        if (node < 0 || interpolation > AnimationInterpolation.CubicSpline
            || !Holds(Times, timeStart, keyCount, keyCount) || !Holds(Values, valueStart, keyCount, keyCount * perKey))
        {
            throw new InvalidDataException("An animation track is out of range.");
        }

        ValidateAscending(keyCount, timeStart);
    }

    static bool Holds(float[] data, int start, int keyCount, long length) =>
        keyCount >= 1 && start >= 0 && start + length <= data.Length;

    void ValidateAscending(int keyCount, int timeStart)
    {
        for (var key = timeStart + 1; key < timeStart + keyCount; key++)
        {
            if (!(Times[key] >= Times[key - 1]))
            {
                throw new InvalidDataException("An animation track's key times are not ascending.");
            }
        }
    }
}
