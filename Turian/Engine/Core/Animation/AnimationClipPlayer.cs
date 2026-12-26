namespace Turian.Engine.Core;

/// <summary>
/// One clip being played by an animator: its time, and its pose, events and root motion on the animator's skeleton.
/// Made by <see cref="AnimatorComponent"/>.
/// </summary>
[PublicAPI]
public sealed partial class AnimationClipPlayer
{
    readonly AnimatorComponent owner;
    bool fresh = true;
    float time;

    SkeletonAsset? target;
    SkeletonAsset? sourceSkeleton;
    AnimationRetargeter? map;
    AnimationPose? source;

    internal AnimationClipPlayer(AnimatorComponent owner, AnimationClipAsset clip, AnimationSetEntry? entry, Guid key)
    {
        this.owner = owner;
        Clip = clip;
        Entry = entry;
        Key = key;
        time = Speed < 0 ? clip.Duration : 0;
        (markers, events) = Markers(owner, clip, entry);
    }

    /// <summary>Gets the clip.</summary>
    public AnimationClipAsset Clip { get; }

    /// <summary>Gets the set entry the clip came from, or <c>null</c> for a clip played directly.</summary>
    public AnimationSetEntry? Entry { get; }

    /// <summary>Gets the identity of the animation, or empty for a clip played directly.</summary>
    public Guid Key { get; }

    /// <summary>Gets whether the clip repeats: the entry's setting, else the animator's.</summary>
    public bool Loop => Entry?.Loop ?? owner.Loop;

    /// <summary>Gets the playback rate: the animator's times the entry's.</summary>
    public float Speed => owner.Speed * (Entry?.Speed ?? 1);

    /// <summary>Gets or sets the position in seconds; setting it raises no events.</summary>
    public float Time
    {
        get => time;
        set
        {
            time = AnimationSampler.WrapTime(value, Clip.Duration, Loop);
            fresh = false;
        }
    }

    internal bool AtEnd => (Speed > 0 && time >= Clip.Duration) || (Speed < 0 && time <= 0);

    /// <summary>Moves the time on.</summary>
    /// <param name="deltaTime">Seconds of game time; <see cref="Speed"/> is applied.</param>
    /// <returns>The stretch of the clip travelled, for events and root motion.</returns>
    public AnimationStep Advance(float deltaTime)
    {
        var delta = deltaTime * Speed;
        if (!(MathF.Abs(delta) > 0))
        {
            return new(time, 0);
        }

        var step = new AnimationStep(time, delta, fresh);
        Span<(float From, float To)> passes = stackalloc (float, float)[AnimationStep.MaxPasses];
        var count = step.Split(Clip.Duration, Loop, passes);
        time = passes[count - 1].To;
        fresh = false;
        return step;
    }

    /// <summary>Fills a pose of the animator's skeleton with the clip at the current time.</summary>
    /// <param name="pose">The pose to overwrite.</param>
    public void Sample(AnimationPose pose) => Sample(time, pose);

    /// <summary>
    /// Fills a pose of the animator's skeleton with the clip at a time, retargeted, and with the root motion taken
    /// off when the animator extracts it. Does nothing before the animator has a skeleton.
    /// </summary>
    /// <param name="at">The time in seconds.</param>
    /// <param name="pose">The pose to overwrite.</param>
    public void Sample(float at, AnimationPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!Prepare())
        {
            return;
        }

        SampleRaw(at, pose);
        if (owner.RootMotionMode != RootMotionMode.None)
        {
            Strip(pose);
        }
    }

    bool Prepare()
    {
        if (owner.TargetSkeleton is not { } skeleton)
        {
            return false;
        }

        if (!ReferenceEquals(target, skeleton))
        {
            Retarget(skeleton);
        }

        return true;
    }

    void Retarget(SkeletonAsset skeleton)
    {
        var id = Clip.Skeleton?.AssetId ?? Guid.Empty;
        sourceSkeleton = Clip.SkeletonInstance
            ?? (id == Guid.Empty || id == skeleton.Id ? skeleton : owner.LoadSkeleton(id));
        target = skeleton;
        map = sourceSkeleton is null ? null : AnimationRetargeter.For(sourceSkeleton, skeleton);
        source = map is { IsDirect: false } ? new AnimationPose(sourceSkeleton!.Names.Count) : null;
        PrepareRoot();
    }

    void SampleRaw(float at, AnimationPose pose)
    {
        pose.Reset(target!);
        if (map is null)
        {
            return;
        }

        if (source is null)
        {
            AnimationSampler.Sample(Clip, at, pose);
        }
        else
        {
            source.Reset(sourceSkeleton!);
            AnimationSampler.Sample(Clip, at, source);
            map.Apply(source, pose);
        }

        SampleMorphs(at, pose);
    }
}
