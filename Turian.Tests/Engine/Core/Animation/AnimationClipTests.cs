using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks the binary form of clips and how their tracks are sampled.</summary>
public class AnimationClipTests
{
    static AnimationClipAsset Sample()
    {
        var clip = Clip(
            (0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 2f], [0, 0, 0, 4, 0, 0]),
            (1, AnimationTarget.Orientation, AnimationInterpolation.Step, [0f], [0, 0, 0, 1]));
        clip.Name = "walk";
        clip.Skeleton = new AssetReference<SkeletonAsset>(Guid.NewGuid());
        return clip;
    }

    static byte[] Bytes(AnimationClipAsset clip)
    {
        using var stream = new MemoryStream();
        clip.Write(stream);
        return stream.ToArray();
    }

    /// <summary>A written clip reads back unchanged.</summary>
    [Fact]
    public void BinaryRoundTrips()
    {
        var clip = Sample();

        var read = AnimationClipAsset.Read(new MemoryStream(Bytes(clip)));

        Assert.Equal(clip.Name, read.Name);
        Assert.Equal(clip.Duration, read.Duration);
        Assert.Equal(clip.Skeleton!.AssetId, read.Skeleton!.AssetId);
        Assert.Equal(clip.Tracks, read.Tracks);
        Assert.Equal(clip.Times, read.Times);
        Assert.Equal(clip.Values, read.Values);
    }

    /// <summary>Bad headers, truncation and hostile counts, ranges and node indices are rejected.</summary>
    [Fact]
    public void CorruptDataIsRejected()
    {
        var good = Bytes(Sample());
        const int trackCount = 4 + 4 + 4 + 4 + 4 + 16;
        const int firstTrack = trackCount + 12;
        var cases = new List<byte[]> { good[..10], good[..^1] };
        foreach (var (offset, value) in new[]
                 {
                     (0, 0), (4, 99), (8, int.MaxValue), (trackCount, int.MaxValue), (trackCount + 4, -1),
                     (trackCount + 8, 0x40000000), (firstTrack, -1), (firstTrack + 6, int.MaxValue),
                     (firstTrack + 10, 2), (firstTrack + 14, int.MaxValue),
                 })
        {
            var bad = good.ToArray();
            BitConverter.TryWriteBytes(bad.AsSpan(offset), value);
            cases.Add(bad);
        }

        foreach (var bad in cases)
        {
            Assert.Throws<InvalidDataException>(() => AnimationClipAsset.Read(new MemoryStream(bad)));
        }
    }

    static float SampleX(AnimationInterpolation mode, float time, float[] values)
    {
        var pose = new AnimationPose(1);
        AnimationSampler.Sample(Clip((0, AnimationTarget.Position, mode, [1f, 3f], values)), time, pose);
        Assert.True(pose.Driven[0]);
        return pose.Positions[0].X;
    }

    /// <summary>Step, linear and Hermite keys give the hand-computed values, held outside the keys.</summary>
    [Fact]
    public void InterpolationModesMatchHandComputedValues()
    {
        float[] plain = [2, 0, 0, 6, 0, 0];

        // Per key: in-tangent, value, out-tangent.
        float[] cubic = [9, 0, 0, 2, 0, 0, 1, 0, 0, -1, 0, 0, 6, 0, 0, 9, 0, 0];

        Assert.Equal(2, SampleX(AnimationInterpolation.Step, 2.9f, plain));
        Assert.Equal(6, SampleX(AnimationInterpolation.Step, 3f, plain));
        Assert.Equal(3, SampleX(AnimationInterpolation.Linear, 1.5f, plain), 1e-5f);
        Assert.Equal(2, SampleX(AnimationInterpolation.Linear, 0f, plain));
        Assert.Equal(6, SampleX(AnimationInterpolation.Linear, 99f, plain));

        // u = 0.5: 0.5*2 + 0.125*2*1 + 0.5*6 - 0.125*2*(-1) = 4.5
        Assert.Equal(4.5f, SampleX(AnimationInterpolation.CubicSpline, 2f, cubic), 1e-5f);
        Assert.Equal(2, SampleX(AnimationInterpolation.CubicSpline, 0f, cubic));
        Assert.Equal(6, SampleX(AnimationInterpolation.CubicSpline, 4f, cubic));
    }

    /// <summary>Orientations take the shorter arc and spline results stay unit length.</summary>
    [Fact]
    public void OrientationsSlerpAlongTheShorterArc()
    {
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var pose = new AnimationPose(2);
        var clip = Clip(
            (0, AnimationTarget.Orientation, AnimationInterpolation.Linear, [0f, 1f],
                [0, 0, 0, 1, -quarter.X, -quarter.Y, -quarter.Z, -quarter.W]),
            (1, AnimationTarget.Orientation, AnimationInterpolation.CubicSpline, [0f, 1f],
            [
                0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0,
                0, 0, 0, 0, quarter.X, quarter.Y, quarter.Z, quarter.W, 0, 0, 0, 0,
            ]));

        AnimationSampler.Sample(clip, 0.5f, pose);

        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(expected, pose.Orientations[0])), 1e-5f);
        Assert.Equal(1, pose.Orientations[1].Length(), 1e-5f);
    }

    /// <summary>Looping wraps in both directions, holding clamps, and an empty clip stays at zero.</summary>
    [Theory]
    [InlineData(2.5f, 2f, true, 0.5f)]
    [InlineData(-0.5f, 2f, true, 1.5f)]
    [InlineData(2f, 2f, true, 2f)]
    [InlineData(2.5f, 2f, false, 2f)]
    [InlineData(-1f, 2f, false, 0f)]
    [InlineData(1f, 0f, true, 0f)]
    public void TimeWrapsOrClamps(float time, float duration, bool loop, float expected) =>
        Assert.Equal(expected, AnimationSampler.WrapTime(time, duration, loop), 1e-5f);

    /// <summary>A negative duration and an unknown target are rejected.</summary>
    [Fact]
    public void ImpossibleValuesAreRejected()
    {
        var negative = Sample();
        negative.Duration = -1;
        var unknown = Sample();
        unknown.Tracks = [new AnimationTrack(0, (AnimationTarget)9, AnimationInterpolation.Step, 1, 0, 0)];

        foreach (var clip in (AnimationClipAsset[])[negative, unknown])
        {
            Assert.Throws<InvalidDataException>(() => AnimationClipAsset.Read(new MemoryStream(Bytes(clip))));
        }
    }
}
