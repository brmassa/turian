namespace Turian.Tests;

/// <summary>Verifies sampling, blending, name matching and restoring of animated morph weights.</summary>
public sealed class MorphAnimationTests : IDisposable
{
    readonly SkinnedModelRig rig = new();
    readonly ServiceProvider services;

    /// <summary>Shares the rig's asset database with the characters.</summary>
    public MorphAnimationTests() =>
        services = new ServiceCollection().AddSingleton(rig.Database).BuildServiceProvider();

    /// <inheritdoc/>
    public void Dispose()
    {
        services.Dispose();
        rig.Dispose();
    }

    static AnimationClipAsset Clip(SkeletonAsset skeleton, string target, AnimationInterpolation mode,
        float[] times, float[] values) => new()
        {
            Duration = times[^1],
            SkeletonInstance = skeleton,
            Times = times,
            Values = values,
            MorphTracks = [new MorphTrack(1, target, mode, times.Length, 0, 0)],
        };

    (AnimatorComponent Animator, SkinnedModelComponent Model, SkeletonAsset Skeleton) Character(
        params string[] targets)
    {
        var meshId = rig.Register(new MeshAsset
        {
            Id = Guid.NewGuid(),
            MorphTargetNames = [.. targets],
            MorphTargetWeights = [.. targets.Select(static (_, i) => i == 0 ? 0.25f : 0f)],
        });
        var skeleton = AnimationTestRigs.Skeleton(["root", "face"], [-1, 0]);
        var holder = new Node { Name = "character" };
        var bone = new Node { Name = "root", Parent = holder };
        var face = new Node { Name = "face", Parent = bone };
        var model = new SkinnedModelComponent { Mesh = new AssetReference<MeshAsset>(meshId) };
        face.AddComponent(model);
        var animator = new AnimatorComponent { SkeletonInstance = skeleton, Loop = false };
        holder.AddComponent(animator);
        holder.Awake(null, services);
        return (animator, model, skeleton);
    }

    /// <summary>Step holds the earlier key; linear interpolates.</summary>
    [Theory]
    [InlineData(AnimationInterpolation.Step, 0.25f, 0f)]
    [InlineData(AnimationInterpolation.Linear, 0.25f, 0.25f)]
    public void Sampling_FollowsInterpolation(AnimationInterpolation mode, float at, float expected)
    {
        var (_, _, skeleton) = Character("smile");
        var clip = Clip(skeleton, "smile", mode, [0, 1], [0, 1]);

        Assert.Equal(expected, AnimationSampler.SampleMorph(clip, clip.MorphTracks[0], at), 1e-5f);
    }

    /// <summary>Cubic keys store tangents around each value.</summary>
    [Fact]
    public void Sampling_CubicUsesTangents()
    {
        var (_, _, skeleton) = Character("smile");
        // in-tangent, value, out-tangent for each of two keys.
        var clip = Clip(skeleton, "smile", AnimationInterpolation.CubicSpline, [0, 1], [0, 0, 2, 0, 1, 0]);

        Assert.Equal(0.75f, AnimationSampler.SampleMorph(clip, clip.MorphTracks[0], 0.5f), 1e-5f);
    }

    /// <summary>The animator writes the weight, fades between clips, and restores the default when a clip stops.</summary>
    [Fact]
    public void Animator_WritesBlendsAndRestores()
    {
        var (animator, model, skeleton) = Character("smile", "frown");
        var smile = Clip(skeleton, "smile", AnimationInterpolation.Linear, [0, 10], [1, 1]);
        var frown = Clip(skeleton, "frown", AnimationInterpolation.Linear, [0, 10], [1, 1]);

        animator.Play(smile);
        animator.Advance(0.1f);
        Assert.Equal(1f, model.GetMorphWeight(0), 1e-5f);

        animator.CrossFade(frown, 1);
        animator.Advance(0.5f);
        Assert.Equal((1 + 0.25f) / 2, model.GetMorphWeight(0), 1e-5f);
        Assert.Equal(0.5f, model.GetMorphWeight(1), 1e-5f);

        animator.Advance(1);
        Assert.Equal(0.25f, model.GetMorphWeight(0), 1e-5f);
        Assert.Equal(1f, model.GetMorphWeight(1), 1e-5f);
    }

    /// <summary>A clip of another skeleton drives the targets of the same names only.</summary>
    [Fact]
    public void Retargeting_MatchesTargetsByName()
    {
        var (animator, model, _) = Character("smile", "frown");
        var other = AnimationTestRigs.Skeleton(["a", "b", "head"], [-1, 0, 1]);
        var clip = Clip(other, "frown", AnimationInterpolation.Linear, [0, 1], [1, 1]);
        clip.MorphTracks = [clip.MorphTracks[0], clip.MorphTracks[0] with { Target = "unknown" }];

        animator.Play(clip);
        animator.Advance(0.1f);

        Assert.Equal(1f, model.GetMorphWeight(1), 1e-5f);
        Assert.Equal(0.25f, model.GetMorphWeight(0), 1e-5f);
    }

    /// <summary>Weights mix by share and rest when nothing adds to them.</summary>
    [Fact]
    public void Pose_MixesWeights()
    {
        MorphChannel[] channels = [new(0, "smile", 0.5f)];
        var a = new AnimationPose(1, channels);
        var b = new AnimationPose(1, channels);
        var mix = new AnimationPose(1, channels);
        a.MorphWeights[0] = 1;
        b.MorphWeights[0] = 0;
        a.MorphDriven[0] = true;

        mix.BeginBlend();
        mix.Accumulate(a, 3);
        mix.Accumulate(b, 1);
        mix.EndBlend(AnimationTestRigs.Skeleton(["n"], [-1]));

        Assert.Equal(0.75f, mix.MorphWeights[0], 1e-5f);
        Assert.True(mix.MorphDriven[0]);
        mix.BeginBlend();
        mix.EndBlend(AnimationTestRigs.Skeleton(["n"], [-1]));
        Assert.Equal(0.5f, mix.MorphWeights[0], 1e-5f);

        mix.CopyFrom(b);
        mix.Blend(a, 0.5f);
        Assert.Equal(0.5f, mix.MorphWeights[0], 1e-5f);
        Assert.True(mix.MorphDriven[0]);
        mix.Blend(a, 1, [0f]);
        Assert.Equal(0.5f, mix.MorphWeights[0], 1e-5f);
    }

    /// <summary>A mistyped target fails and lists the real names.</summary>
    [Fact]
    public void Component_RejectsUnknownTargets()
    {
        var (_, model, _) = Character("smile", "frown");

        var error = Assert.Throws<ArgumentException>(() => model.MorphTargetIndex("smlie"));
        Assert.Contains("smile, frown", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, model.MorphTargetIndex("frown"));
        Assert.False(model.TryGetMorphTargetIndex("smlie", out var missing));
        Assert.Equal(-1, missing);
        Assert.Throws<ArgumentOutOfRangeException>(() => model.SetMorphWeight(2, 1));
        model.SetMorphWeight(1, 1);
        Assert.Equal([0.25f, 1f], model.MorphWeights);
    }

    /// <summary>Driving weights each frame allocates nothing.</summary>
    [Fact]
    public void Animator_DoesNotAllocateWhenSteady()
    {
        var (animator, _, skeleton) = Character("smile");
        animator.Loop = true;
        animator.Play(Clip(skeleton, "smile", AnimationInterpolation.Linear, [0, 1], [0, 1]));
        for (var i = 0; i < 8; i++)
        {
            animator.Advance(0.1f);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 64; i++)
        {
            animator.Advance(0.1f);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
