namespace Turian.Editor.Core;

static partial class ModelAnimationAssets
{
    // Half the angle between two orientations is what their difference measures, so this is about 0.01 degree.
    const float orientationTolerance = 8.7e-5f;
    const float relativeTolerance = 1e-4f;
    const int longestSpan = 64;

    /// <summary>The keys of one animated property as read from a file, before reduction.</summary>
    /// <param name="Node">Skeleton node index.</param>
    /// <param name="Target">Animated part of the node's transform.</param>
    /// <param name="Interpolation">How values between keys are found.</param>
    /// <param name="Times">Key times in seconds.</param>
    /// <param name="Values">Key values packed as <see cref="AnimationTrack"/> defines.</param>
    public readonly record struct Channel(
        int Node, AnimationTarget Target, AnimationInterpolation Interpolation, float[] Times, float[] Values);

    /// <summary>The keys of one morph target weight as read from a file, before reduction.</summary>
    /// <param name="Node">Skeleton node index of the mesh.</param>
    /// <param name="Target">The morph target's name.</param>
    /// <param name="Interpolation">How values between keys are found.</param>
    /// <param name="Times">Key times in seconds.</param>
    /// <param name="Values">One weight a key, three when cubic.</param>
    public readonly record struct WeightChannel(
        int Node, string Target, AnimationInterpolation Interpolation, float[] Times, float[] Values);

    const float weightTolerance = 1e-4f;

    /// <summary>
    /// Builds a clip child, shifting its first key to time zero and dropping keys that interpolation reproduces and
    /// positions and scales that stay at rest.
    /// </summary>
    public static AnimationClipAsset Clip(
        Guid parentAssetId, string filePath, int index, string name, SkeletonAsset skeleton, List<Channel> channels,
        List<WeightChannel>? weights = null)
    {
        weights ??= [];
        var (first, last) = KeySpan(channels, weights);
        var keys = new Keys(first);
        var tracks = new List<AnimationTrack>();
        var positionTolerance = relativeTolerance * Size(skeleton);
        foreach (var channel in channels.Where(static c => c.Times.Length > 0))
        {
            if (AddTrack(channel, skeleton.Rest[channel.Node], positionTolerance, keys) is { } track)
            {
                tracks.Add(track);
            }
        }

        var morphTracks = weights.Where(static c => c.Times.Length > 0)
            .Select(channel => AddMorphTrack(channel, keys))
            .ToArray();

        return new AnimationClipAsset
        {
            Id = AssetIdFactory.Derive(parentAssetId, $"animation:{index}"),
            RelativePath = $"{Path.GetFileName(filePath)}#animation:{name}",
            Name = name,
            Duration = Math.Max(0f, last - first),
            Skeleton = new AssetReference<SkeletonAsset>(skeleton.Id),
            Tracks = [.. tracks],
            MorphTracks = morphTracks,
            Times = [.. keys.Times],
            Values = [.. keys.Values],
        };
    }

    // The keys kept so far, their times counted from the clip's first key.
    sealed class Keys(float start)
    {
        public List<float> Times { get; } = [];

        public List<float> Values { get; } = [];

        public void Add(float[] times, float[] values, List<int> kept, int stride, int offset)
        {
            foreach (var key in kept)
            {
                Times.Add(times[key] - start);
                Values.AddRange(values.AsSpan((key * stride) + offset, stride));
            }
        }
    }

    static (float First, float Last) KeySpan(List<Channel> channels, List<WeightChannel> weights)
    {
        var first = float.MaxValue;
        var last = float.MinValue;
        foreach (var keyTimes in channels.Select(static c => c.Times).Concat(weights.Select(static w => w.Times))
                     .Where(static t => t.Length > 0))
        {
            first = Math.Min(first, keyTimes[0]);
            last = Math.Max(last, keyTimes[^1]);
        }

        return (first, last);
    }

    // Null when the channel only holds the node at its rest position or scale.
    static AnimationTrack? AddTrack(Channel channel, Transform rest, float positionTolerance, Keys keys)
    {
        var (size, tolerance, restValue) = channel.Target switch
        {
            AnimationTarget.Position => (3, positionTolerance, Floats(rest.Position)),
            AnimationTarget.Scale => (3, relativeTolerance, Floats(rest.Scale)),
            _ => (4, orientationTolerance, []),
        };
        var quaternion = channel.Target == AnimationTarget.Orientation;
        var stride = channel.Interpolation == AnimationInterpolation.CubicSpline ? size * 3 : size;
        if (!IsConstant(channel, size, stride, tolerance, quaternion))
        {
            var reduced = Kept(channel.Interpolation, channel.Times, channel.Values, size, tolerance, quaternion);
            return Store(channel, channel.Interpolation, reduced, stride, 0, keys);
        }

        var offset = stride == size ? 0 : size;
        // An animation-only file may rest in a posed frame, so an orientation is kept: other models rest elsewhere.
        if (!quaternion && Near(channel.Values.AsSpan(offset, size), restValue, tolerance, false))
        {
            return null;
        }

        return Store(channel, AnimationInterpolation.Step, [0], size, offset, keys);
    }

    static AnimationTrack Store(Channel channel, AnimationInterpolation interpolation, List<int> kept, int stride,
        int offset, Keys keys)
    {
        var track = new AnimationTrack(
            channel.Node, channel.Target, interpolation, kept.Count, keys.Times.Count, keys.Values.Count);
        keys.Add(channel.Times, channel.Values, kept, stride, offset);
        return track;
    }

    static MorphTrack AddMorphTrack(WeightChannel channel, Keys keys)
    {
        var stride = channel.Interpolation == AnimationInterpolation.CubicSpline ? 3 : 1;
        var kept = Kept(channel.Interpolation, channel.Times, channel.Values, 1, weightTolerance, false);
        var track = new MorphTrack(
            channel.Node, channel.Target, channel.Interpolation, kept.Count, keys.Times.Count, keys.Values.Count);
        keys.Add(channel.Times, channel.Values, kept, stride, 0);
        return track;
    }

    // Only linear keys can be dropped.
    static List<int> Kept(AnimationInterpolation interpolation, float[] times, float[] values, int size,
        float tolerance, bool quaternion) =>
        interpolation == AnimationInterpolation.Linear
            ? Reduce(times, values, size, tolerance, quaternion)
            : [.. Enumerable.Range(0, times.Length)];

    static float[] Floats(Vector3 value) => [value.X, value.Y, value.Z];

    // The diagonal of the box around the rest pose's joints, the yardstick for position errors.
    static float Size(SkeletonAsset skeleton)
    {
        var globals = new Matrix4x4[skeleton.Rest.Count];
        var bounds = Bounds.Empty;
        for (var i = 0; i < globals.Length; i++)
        {
            var rest = skeleton.Rest[i];
            globals[i] = Matrix4x4.CreateScale(rest.Scale) * Matrix4x4.CreateFromQuaternion(rest.Orientation)
                * Matrix4x4.CreateTranslation(rest.Position);
            if (skeleton.Parents[i] >= 0)
            {
                globals[i] *= globals[skeleton.Parents[i]];
            }

            bounds = bounds.Encapsulate(globals[i].Translation);
        }

        return bounds.IsEmpty ? 0f : bounds.Size.Length();
    }

    static bool IsConstant(Channel channel, int size, int stride, float tolerance, bool quaternion)
    {
        var cubic = stride != size;
        var first = channel.Values.AsSpan(cubic ? size : 0, size);
        for (var key = 0; key < channel.Times.Length; key++)
        {
            var at = channel.Values.AsSpan(key * stride, stride);
            if (!Near(at.Slice(cubic ? size : 0, size), first, tolerance, quaternion)
                || (cubic && (at[..size].ContainsAnyExcept(0f) || at[^size..].ContainsAnyExcept(0f))))
            {
                return false;
            }
        }

        return true;
    }

    static bool Near(ReadOnlySpan<float> a, ReadOnlySpan<float> b, float tolerance, bool quaternion)
    {
        var sign = 1f;
        if (quaternion && (a[0] * b[0]) + (a[1] * b[1]) + (a[2] * b[2]) + (a[3] * b[3]) < 0f)
        {
            sign = -1f;
        }

        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
        {
            var difference = a[i] - (sign * b[i]);
            sum += difference * difference;
        }

        return sum <= tolerance * tolerance;
    }

    // Extends each span while every key inside it is reproduced; the span cap keeps this linear in the key count.
    static List<int> Reduce(float[] times, float[] values, int size, float tolerance, bool quaternion)
    {
        List<int> kept = [0];
        var start = 0;
        for (var end = 2; end < times.Length; end++)
        {
            if (end - start <= longestSpan && Reproduces(start, end))
            {
                continue;
            }

            start = end - 1;
            kept.Add(start);
        }

        if (times.Length > 1)
        {
            kept.Add(times.Length - 1);
        }

        return kept;

        bool Reproduces(int from, int to)
        {
            Span<float> between = stackalloc float[4];
            for (var key = from + 1; key < to; key++)
            {
                var amount = (times[key] - times[from]) / (times[to] - times[from]);
                var a = values.AsSpan(from * size, size);
                var b = values.AsSpan(to * size, size);
                if (quaternion)
                {
                    var q = Quaternion.Slerp(
                        new Quaternion(a[0], a[1], a[2], a[3]), new Quaternion(b[0], b[1], b[2], b[3]), amount);
                    (between[0], between[1], between[2], between[3]) = (q.X, q.Y, q.Z, q.W);
                }
                else
                {
                    for (var i = 0; i < size; i++)
                    {
                        between[i] = a[i] + ((b[i] - a[i]) * amount);
                    }
                }

                if (!Near(values.AsSpan(key * size, size), between[..size], tolerance, quaternion))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
