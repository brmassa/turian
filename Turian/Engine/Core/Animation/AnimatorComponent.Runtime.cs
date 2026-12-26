namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    readonly HashSet<Guid> reported = [];
    AnimationClipPlayer? current;
    bool fading;
    bool measured;
    float fadeElapsed;
    float fadeDuration;
    bool engaged;
    bool paused;
    bool chosen;
    bool synced;

    SkeletonAsset? skeleton;
    Node? boundNode;
    Node?[] bound = [];
    AnimationPose? pose;
    AnimationPose? shown;
    AnimationPose? before;
    PoseInertia? inertia;

    // How many frames in a row, up to two, `shown` and `before` hold of one unbroken motion, and the time between them.
    int history;
    bool posed;
    float frameSeconds;

    SkeletonAsset? resolvedSkeleton;
    Guid skeletonId;
    int skeletonVersion;
    Guid clipId;
    int clipVersion;

    /// <summary>The asset database clips and skeletons are read from, or <c>null</c> outside a project.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public AssetDatabase? Assets { get; private set; }

    /// <summary>The loader event assets are read through, or <c>null</c> outside a running game.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public IAssetLoader? AssetLoader { get; private set; }

    /// <summary>Gets or sets a skeleton to use instead of resolving <see cref="Skeleton"/>. Never serialized.</summary>
    [JsonIgnore, Hide]
    public SkeletonAsset? SkeletonInstance { get; set; }

    /// <summary>Gets the clip being played, paused or held, or <c>null</c>.</summary>
    [JsonIgnore, Hide]
    public AnimationClipAsset? CurrentClip => current?.Clip;

    /// <summary>Gets the identity of the animation on show, or empty for a clip played directly or none.</summary>
    [JsonIgnore, Hide]
    public Guid CurrentKey => current?.Key ?? Guid.Empty;

    /// <summary>Gets a value indicating whether <see cref="Pause"/> or <see cref="Sample"/> holds the pose.</summary>
    protected bool IsPaused => paused;

    internal SkeletonAsset? TargetSkeleton => skeleton;

    /// <summary>Gets a value indicating whether playback is moving forward in time.</summary>
    [JsonIgnore, Hide]
    public bool IsPlaying => engaged && !paused && current is not null && (current.Loop || !current.AtEnd);

    /// <summary>Gets or sets the current clip's playback position in seconds.</summary>
    [JsonIgnore, Hide]
    public float Time
    {
        get => current?.Time ?? 0;
        set
        {
            if (current is not null)
            {
                current.Time = value;
                history = 0;
            }
        }
    }

    /// <summary>Gets the playback position as a fraction of the clip's length.</summary>
    [JsonIgnore, Hide]
    public float NormalizedTime => current is { Clip.Duration: > 0 } ? current.Time / current.Clip.Duration : 0;

    /// <summary>Starts a clip from its beginning, or from its end when <see cref="Speed"/> is negative.</summary>
    /// <param name="clip">The clip.</param>
    /// <param name="fadeSeconds">
    /// How long the pose on show takes to settle into the clip, carrying its motion on; zero switches at once.
    /// </param>
    public void Play(AnimationClipAsset clip, float fadeSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(clip);
        Start(CreatePlayer(clip), fadeSeconds);
    }

    void Start(AnimationClipPlayer player, float fadeSeconds)
    {
        chosen = true;
        if (fadeSeconds > 0 && engaged && posed)
        {
            fading = true;
            measured = false;
            fadeElapsed = 0;
            fadeDuration = fadeSeconds;
            properties.Freeze();
            FreezeRootMotion();
        }
        else
        {
            fading = false;
            history = 0;
        }

        current = player;
        engaged = true;
        paused = false;
    }

    /// <summary>Starts a clip by reference; a missing one is logged and ignored.</summary>
    /// <param name="clip">The clip reference.</param>
    /// <param name="fadeSeconds">How long to blend from the pose on show; zero switches at once.</param>
    public void Play(AssetReference<AnimationClipAsset> clip, float fadeSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (LoadClip(clip.AssetId) is { } loaded)
        {
            Play(loaded, fadeSeconds);
        }
    }

    /// <summary>Blends from the pose on show into a clip.</summary>
    /// <param name="clip">The clip.</param>
    /// <param name="seconds">How long the blend takes.</param>
    public void CrossFade(AnimationClipAsset clip, float seconds) => Play(clip, seconds);

    /// <summary>Blends from the pose on show into a clip given by reference.</summary>
    /// <param name="clip">The clip reference.</param>
    /// <param name="seconds">How long the blend takes.</param>
    public void CrossFade(AssetReference<AnimationClipAsset> clip, float seconds) => Play(clip, seconds);

    /// <summary>Holds the current pose until <see cref="Resume"/>.</summary>
    public void Pause() => paused = true;

    /// <summary>Continues after <see cref="Pause"/>.</summary>
    public void Resume() => paused = false;

    /// <summary>Forgets the clip and leaves the nodes where they are.</summary>
    public void Stop()
    {
        chosen = true;
        engaged = false;
        current = null;
        fading = posed = false;
        properties.Release();
    }

    /// <summary>Poses the nodes at a time of the current clip and pauses there, for scrubbing.</summary>
    /// <param name="time">The time in seconds.</param>
    public void Sample(float time)
    {
        Sync();
        if (current is null)
        {
            return;
        }

        fading = false;
        engaged = true;
        paused = true;
        Time = time;
        Advance(0);
    }

    /// <summary>Does one frame's work: advances the clips and writes the animated nodes.</summary>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void Advance(float deltaTime)
    {
        BeginRootMotion();
        Sync();
        if (!engaged || pose is null || shown is null || before is null)
        {
            return;
        }

        if (skeleton is not null)
        {
            pose.Reset(skeleton);
        }

        var elapsed = paused ? 0 : deltaTime;
        Evaluate(elapsed, pose);

        WriteNodes(pose, shown);
        WriteMorphWeights(pose, shown);
        if (elapsed > 0)
        {
            before.CopyFrom(shown);
            frameSeconds = elapsed;
            history = Math.Min(history + 1, 2);
        }

        shown.CopyFrom(pose);
        posed = true;
        EndRootMotion(elapsed);
        properties.Apply();
        Deliver();
    }

    // A node that stopped being driven is written once more, at the rest value the reset gave it.
    void WriteNodes(AnimationPose pose, AnimationPose shown)
    {
        for (var i = 0; i < bound.Length; i++)
        {
            if ((pose.Driven[i] || shown.Driven[i]) && bound[i] is { } node)
            {
                node.Transform = pose[i];
            }
        }
    }

    /// <summary>Produces this frame's pose; override it to drive the skeleton with more than one clip.</summary>
    /// <param name="deltaTime">Seconds since the previous frame; zero while paused.</param>
    /// <param name="pose">The pose at rest, to be filled with its animated nodes marked as driven.</param>
    protected virtual void Evaluate(float deltaTime, AnimationPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (current is null)
        {
            return;
        }

        var step = current.Advance(deltaTime);
        var weight = 1f;
        if (fading)
        {
            fadeElapsed += deltaTime;
            weight = Math.Min(fadeElapsed / fadeDuration, 1);
            fading = weight < 1;
        }

        current.Sample(pose);
        RaiseEvents(current, step);
        AddProperties(current, weight);
        AddRootMotion(current, step, weight);
        if (!fading)
        {
            return;
        }

        properties.AddFrozen(1 - weight);
        AddFrozenRootMotion(deltaTime, 1 - weight);
        if (!measured)
        {
            measured = true;
            inertia ??= new PoseInertia(pose.Count, pose.MorphWeights.Length);
            inertia.Begin(shown!, before!, history > 1 ? frameSeconds : 0, pose, fadeDuration);
        }

        inertia!.Apply(pose, fadeElapsed);
    }

    // Picks up changed references, reimports and a new skeleton.
    void Sync()
    {
        var version = Assets is { } assets ? AnimationAssetCache.Of(assets).Version : 0;
        SyncSkeleton(version);
        SyncClip(version);
    }

    void SyncSkeleton(int version)
    {
        ResolveSkeleton(version);
        var wanted = SkeletonInstance ?? resolvedSkeleton;
        if (!ReferenceEquals(wanted, skeleton) || !ReferenceEquals(Node, boundNode))
        {
            Rebind(wanted);
        }
    }

    void ResolveSkeleton(int version)
    {
        var id = Skeleton?.AssetId ?? Guid.Empty;
        if (SkeletonInstance is not null || (id == skeletonId && version == skeletonVersion))
        {
            return;
        }

        resolvedSkeleton = id == Guid.Empty ? null : LoadSkeleton(id);
        skeletonId = id;
        skeletonVersion = version;
    }

    void Rebind(SkeletonAsset? wanted)
    {
        // shortcut: nodes added under the component afterwards are not picked up; rebind on hierarchy changes if
        // rigs get built at runtime.
        skeleton = wanted;
        boundNode = Node;
        fading = posed = false;
        history = 0;
        inertia = null;
        properties.Release();
        if (Node is null)
        {
            bound = [];
            pose = shown = before = null;
            return;
        }

        // Without a skeleton the poses are empty, so an animator can still play property tracks.
        bound = wanted is null ? [] : SkeletonBinding.Bind(Node, wanted);
        var morphs = BindMorphs();
        pose = new AnimationPose(bound.Length, morphs);
        shown = new AnimationPose(bound.Length, morphs);
        before = new AnimationPose(bound.Length, morphs);
    }

    void SyncClip(int version)
    {
        var id = Clip?.AssetId ?? Guid.Empty;
        if (synced && id == clipId && version == clipVersion)
        {
            return;
        }

        var first = !synced;
        var changed = id != clipId;
        synced = true;
        clipId = id;
        clipVersion = version;
        if (first)
        {
            StartInitialClip(id);
        }
        else if (changed)
        {
            SwitchClip(id);
        }
        else
        {
            ReloadClip();
        }
    }

    void StartInitialClip(Guid id)
    {
        if (chosen)
        {
            return;
        }

        current = InitialPlayer(id);
        engaged = PlayOnStart;
    }

    AnimationClipPlayer? InitialPlayer(Guid id)
    {
        if (LoadClip(id) is { } start)
        {
            return CreatePlayer(start);
        }

        return id == Guid.Empty && InitialKey is { } key ? CreateKeyPlayer(key.Id, key.Name) : null;
    }

    void SwitchClip(Guid id)
    {
        if (LoadClip(id) is { } next)
        {
            Play(next);
        }
        else
        {
            Stop();
        }
    }

    // A reimport replaces the clip on show without losing its place.
    void ReloadClip()
    {
        if (current is not null && Assets is { } assets
            && AnimationClipAsset.Resolve(assets, current.Clip.Id) is { } reloaded
            && !ReferenceEquals(reloaded, current.Clip))
        {
            current = new AnimationClipPlayer(this, reloaded, current.Entry, current.Key) { Time = current.Time };
        }
    }

    AnimationClipAsset? LoadClip(Guid id)
    {
        if (id == Guid.Empty)
        {
            return null;
        }

        var clip = Assets is { } assets ? AnimationClipAsset.Resolve(assets, id) : null;
        if (clip is null)
        {
            Report(id, "clip");
        }

        return clip;
    }

    internal SkeletonAsset? LoadSkeleton(Guid id)
    {
        var loaded = Assets is { } assets ? SkeletonAsset.Resolve(assets, id) : null;
        if (loaded is null)
        {
            Report(id, "skeleton");
        }

        return loaded;
    }

    void Report(Guid id, string kind)
    {
        if (reported.Add(id))
        {
            Log.Logger.LogWarning("Animator on {Node} cannot load {Kind} {AssetId}", Node?.Name, kind, id);
        }
    }
}
