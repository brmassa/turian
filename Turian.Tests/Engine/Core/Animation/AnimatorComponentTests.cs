using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks playback, fading and the game loop's driving of animators.</summary>
[Collection(SerialTests.Name)]
public class AnimatorComponentTests
{
    static SkeletonAsset Bones() => Skeleton(["a", "b"], [-1, 0]);

    /// <summary>Time advances by speed, wraps when looping and holds when not.</summary>
    [Fact]
    public void PlaybackFollowsSpeedAndLoop()
    {
        var (root, animator) = Scene(Bones());
        var clip = Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 2f], [0, 0, 0, 2, 0, 0]));

        animator.Play(clip);
        animator.Advance(2.5f);
        Assert.Equal(0.5f, root.Children[0].Position.X, 1e-5f);
        Assert.Equal(0.25f, animator.NormalizedTime, 1e-5f);

        animator.Loop = false;
        animator.Advance(9);
        Assert.Equal(2, root.Children[0].Position.X, 1e-5f);
        Assert.False(animator.IsPlaying);

        animator.Speed = -1;
        animator.Advance(0.5f);
        Assert.True(animator.IsPlaying);
        Assert.Equal(1.5f, animator.Time, 1e-5f);

        animator.Pause();
        animator.Advance(1);
        Assert.Equal(1.5f, animator.Time, 1e-5f);

        animator.Sample(1);
        Assert.Equal(1, root.Children[0].Position.X, 1e-5f);
        Assert.Same(clip, animator.CurrentClip);
    }

    /// <summary>A fade is half way at half time, and interrupting it carries on from the pose on show.</summary>
    [Fact]
    public void CrossFadeBlendsAndCanBeInterrupted()
    {
        var (root, animator) = Scene(Bones());
        var node = root.Children[0];
        animator.Play(Hold(0, 2));
        animator.Advance(0.1f);

        animator.CrossFade(Hold(0, 6), 1);
        animator.Advance(0.5f);
        Assert.Equal(4, node.Position.X, 1e-5f);

        animator.CrossFade(Hold(0, 10), 1);
        animator.Advance(0);
        Assert.Equal(4, node.Position.X, 1e-5f);
        animator.Advance(0.5f);
        Assert.InRange(node.Position.X, 7, 10);
        animator.Advance(0.6f);
        Assert.Equal(10, node.Position.X, 1e-5f);
    }

    /// <summary>A fade carries the speed on, never passes its goal, and turns joints along the shorter arc.</summary>
    [Fact]
    public void CrossFadeKeepsTheMotionGoing()
    {
        const float dt = 0.01f;
        var (root, animator) = Scene(Bones());
        var node = root.Children[0];
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        animator.Play(Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 1f], [0, 0, 0, 4, 0, 0]),
            (0, AnimationTarget.Orientation, AnimationInterpolation.Linear, [0f], [-turn.X, -turn.Y, -turn.Z, -turn.W])));
        for (var i = 0; i < 25; i++)
        {
            animator.Advance(dt);
        }

        animator.CrossFade(Hold(0, 2), 0.5f);
        var last = node.Position.X;
        var angle = 1f;
        for (var i = 0; i < 50; i++)
        {
            animator.Advance(dt);
            var step = node.Position.X - last;
            Assert.InRange(step, -1e-5f, (4 * dt * 1.2f) + 1e-5f);
            if (i == 0)
            {
                Assert.True(step > 2 * dt, $"the first step of {step} dropped the speed");
            }

            var now = 2 * MathF.Acos(Math.Clamp(MathF.Abs(node.Orientation.W), 0, 1));
            Assert.InRange(now, 0, angle + 1e-3f);
            (last, angle) = (node.Position.X, now);
        }

        Assert.Equal(2, node.Position.X, 1e-4f);
        Assert.Equal(0, angle, 1e-2f);
    }

    /// <summary>The distance starts at the given speed, only shrinks and is gone in time.</summary>
    [Theory]
    [InlineData(2f, 0f)]
    [InlineData(-3f, 4f)]
    [InlineData(1f, -100f)]
    [InlineData(1f, 5f)]
    [InlineData(0f, 5f)]
    public void InertialDecayShrinksToZero(float offset, float velocity)
    {
        var decay = new InertialDecay(offset, velocity, 0.5f);

        Assert.Equal(offset, decay.At(0), 1e-5f);
        Assert.Equal(0, decay.At(0.5f), 1e-4f);
        var last = MathF.Abs(offset);
        for (var i = 1; i <= 100; i++)
        {
            var now = decay.At(i * 0.005f);
            Assert.InRange(MathF.Abs(now), 0, last + 1e-4f);
            Assert.True(now * offset >= -1e-3f, "passed zero");
            last = MathF.Abs(now);
        }

        if (offset * velocity < 0)
        {
            Assert.Equal(velocity, (decay.At(1e-3f) - offset) / 1e-3f, MathF.Abs(velocity) * 0.2f);
        }
    }

    /// <summary>A difference put back on its reference gives the pose, and adds to others by weight and mask.</summary>
    [Fact]
    public void DifferencesAddToAnyPose()
    {
        var skeleton = Bones();
        MorphChannel[] channels = [new(1, "smile", 0.25f)];
        AnimationPose Make(Transform first, float morph)
        {
            var pose = new AnimationPose(2, channels);
            pose.Reset(skeleton);
            pose[0] = first;
            pose.MorphWeights[0] = morph;
            pose.Driven[0] = pose.MorphDriven[0] = true;
            return pose;
        }

        var bend = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        var reference = Make(new() { Position = Vector3.UnitX, Orientation = turn, Scale = new(2) }, 0.5f);
        var full = new Transform { Position = new(3, 0, 0), Orientation = turn * bend, Scale = new(4) };
        var difference = Make(full, 1);
        difference.Positions[1] = Vector3.One;
        difference.Subtract(reference);
        Assert.Equal(Transform.Identity, difference[1]);

        var back = Make(reference[0], 0.5f);
        back.Add(difference, 1);
        Assert.Equal(3, back.Positions[0].X, 1e-5f);
        Assert.Equal(4, back.Scales[0].X, 1e-5f);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(full.Orientation, back.Orientations[0])), 1e-5f);
        Assert.Equal(1, back.MorphWeights[0], 1e-5f);
        Assert.False(back.Driven[1]);

        var other = Make(Transform.Identity, 0);
        other.Driven[0] = false;
        other.Add(difference, 0.5f, [1, 0]);
        Assert.Equal(1, other.Positions[0].X, 1e-5f);
        Assert.Equal(1.5f, other.Scales[0].X, 1e-5f);
        Assert.Equal(0.4f, 2 * MathF.Acos(other.Orientations[0].W), 1e-3f);
        Assert.Equal(0, other.MorphWeights[0], 1e-5f);
        Assert.True(other.Driven[0]);
        other.Add(difference, 1, [0, 1]);
        Assert.Equal(1, other.Positions[0].X, 1e-5f);
    }

    /// <summary>Only animated nodes are written, and a node the next clip leaves alone returns to rest once.</summary>
    [Fact]
    public void UnanimatedNodesAreLeftAlone()
    {
        var (root, animator) = Scene(Bones());
        var first = root.Children[0];
        var second = first.Children[0];
        second.Position = Vector3.UnitY;
        animator.Play(Hold(0, 2));
        animator.Advance(0.1f);
        Assert.Equal(Vector3.UnitY, second.Position);

        animator.Play(Hold(1, 3));
        animator.Advance(0.1f);
        Assert.Equal(Vector3.Zero, first.Position);
        first.Position = Vector3.UnitZ;
        animator.Advance(0.1f);
        Assert.Equal(Vector3.UnitZ, first.Position);
    }

    /// <summary>A reference that cannot be loaded leaves the nodes alone.</summary>
    [Fact]
    public void MissingClipsChangeNothing()
    {
        var (root, animator) = Scene(Bones());
        root.Children[0].Position = Vector3.UnitY;
        animator.Clip = new AssetReference<AnimationClipAsset>(Guid.NewGuid());

        animator.Advance(0.1f);
        animator.Play(animator.Clip);
        animator.Advance(0.1f);

        Assert.Null(animator.CurrentClip);
        Assert.Equal(Vector3.UnitY, root.Children[0].Position);
    }

    /// <summary>Steady playback, direct or retargeted, allocates nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SteadyPlaybackAllocatesNothing(bool retargeted)
    {
        var source = AnimationRetargeterTests.Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = retargeted
            ? AnimationRetargeterTests.Humanoid(100, Quaternion.Identity, Quaternion.Identity, 0.7f, 2)
            : source;
        var (_, animator) = Scene(target);
        var clip = Clip((1, AnimationTarget.Orientation, AnimationInterpolation.Linear, [0f, 1f],
            [0, 0, 0, 1, 0, 1, 0, 0]));
        clip.SkeletonInstance = source;
        animator.Play(clip);
        animator.Advance(0.016f);
        animator.CrossFade(clip, 1000);
        for (var i = 0; i < 100; i++)
        {
            animator.Advance(0.016f);
        }

        Assert.Equal(0, AllocationProbe.Minimum(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                animator.Advance(0.016f);
            }
        }));
    }

    /// <summary>The exported runtime's loop advances animators with the scaled frame time.</summary>
    [Fact]
    public void TheGameLoopDrivesAnimators()
    {
        var project = Directory.CreateTempSubdirectory("turian-animation-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(project, "Assets"));
            using var runtime = GameRuntime.Start(new GamePlayerContext(project, NullLogger.Instance,
                static services => services.BuildServiceProvider()), new BufferedInputSource());
            var (root, animator) = Scene(Bones());
            animator.Play(Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 2f],
                [0, 0, 0, 2, 0, 0])));
            root.Awake(null);
            runtime.Scenes.AdoptScene(Guid.NewGuid(), root);

            runtime.Ticker.Tick(0.1);
            Assert.Equal(0.1f, root.Children[0].Position.X, 1e-5f);

            runtime.Ticker.TimeScale = 0;
            runtime.Ticker.Tick(0.1);
            Assert.Equal(0.1f, animator.Time, 1e-5f);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }
}
