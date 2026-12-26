using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks selecting animations by typed identity through an animation set.</summary>
[Collection(SerialTests.Name)]
public class AnimationKeyTests
{
    [TypeId("eebf96b1-bd95-425b-b7d7-76ae7d9d99b4")]
    sealed class Walking : IAnimationKey;

    [TypeId("e3a18f4a-0af3-4b80-a674-c79f826343d9")]
    sealed class Waving : IAnimationKey;

    static (Node Root, AnimatorComponent Animator, AnimationSetAsset Set) Rig()
    {
        var (root, animator) = Scene(Skeleton(["a", "b"], [-1, 0]));
        var set = new AnimationSetAsset();
        animator.Animations = set;
        return (root, animator, set);
    }

    static AnimationSetEntry Entry<TKey>(AnimationSetAsset set, AnimationClipAsset clip)
        where TKey : class, IAnimationKey
    {
        var entry = set.Add<TKey>(new AssetReference<AnimationClipAsset>());
        entry.ClipInstance = clip;
        set.NotifyChanged(nameof(set.Entries));
        return entry;
    }

    /// <summary>A code key and an authored key with its id name one entry, and the same key does not restart.</summary>
    [Fact]
    public void KeysSelectEntries()
    {
        var (root, animator, set) = Rig();
        Entry<Walking>(set, Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 2f],
            [0, 0, 0, 2, 0, 0]))).FadeSeconds = 0;
        var authored = new AnimationKeyAsset { Id = TypeRegistry.GetIdOrThrow(typeof(Walking)), Name = "Walking" };

        Assert.Same(set.Find<Walking>(), set.Find(authored));
        Assert.True(animator.Play<Walking>());
        animator.Advance(0.5f);
        Assert.True(animator.IsPlayingKey(authored));
        Assert.False(animator.IsPlayingKey<Waving>());
        Assert.Equal(authored.Id, animator.CurrentKey);

        Assert.True(animator.Play(authored));
        animator.Advance(0.25f);
        Assert.Equal(0.75f, animator.Time, 1e-5f);

        Assert.True(animator.Play<Walking>(restart: true));
        animator.Advance(0.25f);
        Assert.Equal(0.25f, root.Children[0].Position.X, 1e-5f);
    }

    /// <summary>Entry settings shape its playback without changing the component's, and set the default fade.</summary>
    [Fact]
    public void EntrySettingsApplyToTheirPlayback()
    {
        var (root, animator, set) = Rig();
        Entry<Walking>(set, Hold(0, 2));
        var waving = Entry<Waving>(set, Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 1f],
            [6, 0, 0, 6, 0, 0])));
        waving.Loop = false;
        waving.Speed = 2;
        waving.FadeSeconds = 1;
        animator.Speed = 0.5f;
        animator.Play<Walking>();
        animator.Advance(0);

        animator.Play<Waving>();
        animator.Advance(0.5f);
        Assert.Equal(4, root.Children[0].Position.X, 1e-5f);
        Assert.Equal(0.5f, animator.Time, 1e-5f);
        animator.Advance(9);
        Assert.Equal(1, animator.Time, 1e-5f);
        Assert.False(animator.IsPlaying);
        Assert.True(animator.Loop);
        Assert.Equal(0.5f, animator.Speed);
    }

    /// <summary>A missing key keeps the current clip and is logged once.</summary>
    [Fact]
    public void AMissingKeyIsReportedOnceAndKeepsPlaying()
    {
        var (_, animator, set) = Rig();
        var clip = Hold(0, 2);
        Entry<Walking>(set, clip);
        animator.Play<Walking>();
        var warnings = new Warnings();
        using var factory = new LoggerFactory([warnings]);
        Log.Configure(factory);
        try
        {
            Assert.False(animator.Play<Waving>());
            Assert.False(animator.Play(new AnimationKeyAsset { Id = TypeRegistry.GetIdOrThrow(typeof(Waving)) }));
        }
        finally
        {
            Log.Configure(NullLoggerFactory.Instance);
        }

        Assert.Same(clip, animator.CurrentClip);
        var message = Assert.Single(warnings.Messages);
        Assert.Contains(nameof(Waving), message);
        Assert.Contains(set.Id.ToString(), message);
    }

    /// <summary>Keys not found are looked up in the base sets, and a cycle of bases ends.</summary>
    [Fact]
    public void BaseSetsFillInAndCyclesEnd()
    {
        var shared = new AnimationSetAsset();
        var walk = Entry<Walking>(shared, Hold(0, 1));
        var own = new AnimationSetAsset { Base = shared };
        Assert.Same(walk, own.Find<Walking>());

        shared.Base = own;
        Assert.Null(own.Find<Waving>());
        Assert.Contains(own.Validate(), static error => error.Contains("cycle", StringComparison.Ordinal));
    }

    /// <summary>Repeated keys, missing keys and missing clips are reported.</summary>
    [Fact]
    public void ValidateFindsBrokenEntries()
    {
        var set = new AnimationSetAsset();
        set.Add<Walking>(new AssetReference<AnimationClipAsset>(Guid.NewGuid()));
        Assert.Empty(set.Validate());
        set.Add<Walking>(new AssetReference<AnimationClipAsset>());
        set.Add(new AnimationSetEntry());

        Assert.Equal(4, set.Validate().Count);
    }

    /// <summary>With no clip, the initial key starts playing.</summary>
    [Fact]
    public void InitialKeyPlaysOnStart()
    {
        var (root, animator, set) = Rig();
        Entry<Walking>(set, Hold(0, 3));
        animator.InitialKey = new AnimationKeyAsset { Id = TypeRegistry.GetIdOrThrow(typeof(Walking)) };

        animator.Advance(0.1f);

        Assert.Equal(3, root.Children[0].Position.X, 1e-5f);
        Assert.Equal(animator.InitialKey.Id, animator.CurrentKey);
    }

    /// <summary>A set survives saving: entries, markers and the base reference.</summary>
    [Fact]
    public void ASetRoundTrips()
    {
        var baseSet = new AnimationSetAsset();
        var set = new AnimationSetAsset { Base = baseSet };
        var entry = set.Add<Walking>(new AssetReference<AnimationClipAsset>(Guid.NewGuid()));
        entry.Loop = false;
        entry.Speed = 3;
        entry.Events.Add(AnimationEventMarker.Of<AnimationEventTests.Step>(0.5f));

        var loaded = Assert.IsType<AnimationSetAsset>(Serializer.LoadData<DataAsset>(
            Serializer.Serialize<DataAsset>(set)));
        ObjectReferences.ResolveDataAsset(loaded, id => id == baseSet.Id ? baseSet : null);

        var copy = loaded.Find<Walking>()!;
        Assert.Equal(entry.Clip!.AssetId, copy.Clip!.AssetId);
        Assert.False(copy.Loop);
        Assert.Equal(3, copy.Speed);
        Assert.Equal(0.5f, Assert.Single(copy.Events).Time);
        Assert.Equal(entry.Events[0].Event!.AssetId, copy.Events[0].Event!.AssetId);
        Assert.Same(baseSet, loaded.Base);
    }

    sealed class Warnings : ILogger, ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));

        public void Dispose()
        {
        }
    }

    /// <summary>A set forgets its lookup on a reset, so entries added without notice are then found.</summary>
    [Fact]
    public void ResettingASetDropsItsLookup()
    {
        var set = new AnimationSetAsset();
        Assert.Null(set.Find<Walking>());
        set.Add<Walking>(new AssetReference<AnimationClipAsset>(Guid.NewGuid()));

        set.ResetRuntime();

        Assert.NotNull(set.Find<Walking>());
    }
}
