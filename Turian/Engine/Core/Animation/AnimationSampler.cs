namespace Turian.Engine.Core;

/// <summary>Evaluates a clip's tracks at a point in time.</summary>
[PublicAPI]
public static class AnimationSampler
{
    /// <summary>Maps a playback time into the clip: wrapped when looping, held at the ends otherwise.</summary>
    /// <param name="time">The time in seconds, possibly outside the clip.</param>
    /// <param name="duration">The clip's length in seconds.</param>
    /// <param name="loop">Whether the clip repeats.</param>
    /// <returns>A time between zero and <paramref name="duration"/>.</returns>
    public static float WrapTime(float time, float duration, bool loop)
    {
        if (!(duration > 0))
        {
            return 0;
        }

        if (loop && (time < 0 || time > duration))
        {
            time %= duration;
            time = time < 0 ? time + duration : time;
        }

        return Math.Clamp(time, 0, duration);
    }

    /// <summary>
    /// Writes the animated properties into <paramref name="pose"/> and marks their nodes as driven; everything else
    /// keeps its value.
    /// </summary>
    /// <param name="clip">The clip.</param>
    /// <param name="time">The time in seconds; keys are held before the first and after the last.</param>
    /// <param name="pose">A pose of the clip's skeleton.</param>
    public static void Sample(AnimationClipAsset clip, float time, AnimationPose pose)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(pose);
        foreach (var track in clip.Tracks)
        {
            if (track.Node >= pose.Count)
            {
                continue;
            }

            var value = Value(clip, track.Target == AnimationTarget.Orientation ? 4 : 3, track.Interpolation,
                track.KeyCount, track.TimeStart, track.ValueStart, time);
            pose.Driven[track.Node] = true;
            switch (track.Target)
            {
                case AnimationTarget.Position:
                    pose.Positions[track.Node] = value.AsVector3();
                    break;
                case AnimationTarget.Orientation:
                    pose.Orientations[track.Node] = new Quaternion(value.X, value.Y, value.Z, value.W);
                    break;
                default:
                    pose.Scales[track.Node] = value.AsVector3();
                    break;
            }
        }
    }

    /// <summary>Gets a morph track's weight at a time; keys are held before the first and after the last.</summary>
    /// <param name="clip">The clip that owns the track.</param>
    /// <param name="track">The track.</param>
    /// <param name="time">The time in seconds.</param>
    public static float SampleMorph(AnimationClipAsset clip, in MorphTrack track, float time)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return Value(clip, 1, track.Interpolation, track.KeyCount, track.TimeStart, track.ValueStart, time).X;
    }

    static Vector4 Value(AnimationClipAsset clip, int width, AnimationInterpolation interpolation, int keyCount,
        int timeStart, int valueStart, float time)
    {
        ReadOnlySpan<float> times = clip.Times.AsSpan(timeStart, keyCount);
        var cubic = interpolation == AnimationInterpolation.CubicSpline;
        var stride = cubic ? width * 3 : width;
        var first = valueStart + (cubic ? width : 0);
        var key = FindKey(times, time);
        var from = Load(clip.Values, first + (key * stride), width);
        if (interpolation == AnimationInterpolation.Step || key == times.Length - 1 || time <= times[key])
        {
            return from;
        }

        var span = times[key + 1] - times[key];
        var u = (time - times[key]) / span;
        var to = Load(clip.Values, first + ((key + 1) * stride), width);
        if (!cubic)
        {
            return Linear(from, to, u, width);
        }

        var outTangent = Load(clip.Values, first + (key * stride) + width, width);
        var inTangent = Load(clip.Values, first + ((key + 1) * stride) - width, width);
        var u2 = u * u;
        var u3 = u2 * u;
        var result = (((2 * u3) - (3 * u2) + 1) * from) + ((u3 - (2 * u2) + u) * span * outTangent)
            + (((-2 * u3) + (3 * u2)) * to) + ((u3 - u2) * span * inTangent);
        return width == 4 ? Vector4.Normalize(result) : result;
    }

    // The last key at or before the time, or the first one when the time is before them all.
    static int FindKey(ReadOnlySpan<float> times, float time)
    {
        if (time >= times[^1])
        {
            return times.Length - 1;
        }

        if (!(time > times[0]))
        {
            return 0;
        }

        var key = times.BinarySearch(time);
        return key < 0 ? ~key - 1 : key;
    }

    static Vector4 Linear(Vector4 from, Vector4 to, float u, int width)
    {
        if (width != 4)
        {
            return Vector4.Lerp(from, to, u);
        }

        var rotation = Quaternion.Slerp(new Quaternion(from.X, from.Y, from.Z, from.W),
            new Quaternion(to.X, to.Y, to.Z, to.W), u);
        return new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W);
    }

    static Vector4 Load(float[] values, int index, int width) => width == 1
        ? new(values[index], 0, 0, 0)
        : new(values[index], values[index + 1], values[index + 2], width == 4 ? values[index + 3] : 0);
}
