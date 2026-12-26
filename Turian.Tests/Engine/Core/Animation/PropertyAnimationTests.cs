using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>A component with one property of every animatable type.</summary>
[TypeId("0e1d5a0d-9a57-4c3e-9a0b-2b2f4f4a9c11")]
class AnimatedProbe : Component
{
    public enum Mood : byte
    {
        Calm,
        Angry = 200,
    }

    public float Single { get; set; } = 1;

    public double Double { get; set; } = 1;

    public int Int { get; set; } = 1;

    public bool Flag { get; set; }

    public Mood Feeling { get; set; }

    public Vector2 Two { get; set; }

    public Vector3 Three { get; set; }

    public Vector4 Four { get; set; }

    public Color Tint { get; set; } = Color.White;

    public Quaternion Turn { get; set; } = Quaternion.Identity;

    public string Text { get; set; } = "";

    [JsonIgnore]
    public float Hidden { get; set; }
}

/// <summary>Checks what property tracks drive, how they blend and what they give back.</summary>
[Collection(SerialTests.Name)]
public class PropertyAnimationTests
{
    [TypeId("8c0b6a4e-51a1-4b1d-93c0-3f7c2a9b1e01")]
    sealed class On : IAnimationKey;

    [TypeId("8c0b6a4e-51a1-4b1d-93c0-3f7c2a9b1e02")]
    sealed class Other : IAnimationKey;

    [TypeId("8c0b6a4e-51a1-4b1d-93c0-3f7c2a9b1e03")]
    sealed class Lamp : IAnimationSlotKey;

    static AnimationSetEntry Entry<TKey>(AnimatorComponent animator, params PropertyTrack[] tracks)
        where TKey : class, IAnimationKey
    {
        var asset = new PropertyAnimationAsset();
        foreach (var track in tracks)
        {
            asset.Add(track);
        }

        animator.Animations ??= new AnimationSetAsset();
        return animator.Animations.Add(new AnimationSetEntry
        {
            Key = new(TypeRegistry.GetIdOrThrow(typeof(TKey))),
            PropertiesInstance = asset,
            FadeSeconds = 0,
        });
    }

    static (Node Root, AnimatorComponent Animator, AnimatedProbe Probe) Rig()
    {
        var root = new Node { Name = "Model" };
        var animator = new AnimatorComponent();
        var probe = new AnimatedProbe();
        root.AddComponent(animator);
        root.AddComponent(probe);
        return (root, animator, probe);
    }

    static PropertyTrack<float> Single(float value) =>
        PropertyTrack.For<AnimatedProbe, float>(static p => p.Single).Key(0, value);

    static void Play<TKey>(AnimatorComponent animator, float fade = 0) where TKey : class, IAnimationKey
    {
        Assert.True(animator.Play<TKey>(fade));
    }

    /// <summary>Every supported type interpolates, or steps, to the right value.</summary>
    [Fact]
    public void EveryValueTypeIsDriven()
    {
        var (_, animator, probe) = Rig();
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        Entry<On>(animator,
            PropertyTrack.For<AnimatedProbe, float>(static p => p.Single).Key(1, 4).Key(0, 2),
            PropertyTrack.For<AnimatedProbe, double>(static p => p.Double).Key(0, 2).Key(1, 4),
            PropertyTrack.For<AnimatedProbe, int>(static p => p.Int).Key(0, 7).Key(1, 9),
            PropertyTrack.For<AnimatedProbe, bool>(static p => p.Flag).Key(0, true).Key(1, false),
            PropertyTrack.For<AnimatedProbe, AnimatedProbe.Mood>(static p => p.Feeling)
                .Key(0, AnimatedProbe.Mood.Angry),
            PropertyTrack.For<AnimatedProbe, Vector2>(static p => p.Two).Key(0, Vector2.Zero).Key(1, Vector2.One),
            PropertyTrack.For<AnimatedProbe, Vector3>(static p => p.Three).Key(0, Vector3.Zero).Key(1, Vector3.One),
            PropertyTrack.For<AnimatedProbe, Vector4>(static p => p.Four).Key(0, Vector4.Zero).Key(1, Vector4.One),
            PropertyTrack.For<AnimatedProbe, Color>(static p => p.Tint).Key(0, Color.White)
                .Key(1, new Color(0, 0, 0, 0)),
            PropertyTrack.For<AnimatedProbe, Quaternion>(static p => p.Turn).Key(0, Quaternion.Identity).Key(1, turn));
        Play<On>(animator);

        animator.Advance(0.5f);

        Assert.Equal(3, probe.Single, 1e-5f);
        Assert.Equal(3, probe.Double, 1e-5);
        Assert.Equal(7, probe.Int);
        Assert.True(probe.Flag);
        Assert.Equal(AnimatedProbe.Mood.Angry, probe.Feeling);
        Assert.Equal(new Vector2(0.5f), probe.Two);
        Assert.Equal(new Vector3(0.5f), probe.Three);
        Assert.Equal(new Vector4(0.5f), probe.Four);
        Assert.Equal(0.5f, probe.Tint.G, 1e-5f);
        Assert.Equal(0.5f, probe.Tint.A, 1e-5f);
        var half = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(half, probe.Turn)), 1e-5f);
    }

    /// <summary>A cubic spline follows its tangents and a step track holds its earlier key.</summary>
    [Fact]
    public void Interpolations()
    {
        var (_, animator, probe) = Rig();
        var cubic = Single(0).Key(1, 0).Interpolate(AnimationInterpolation.CubicSpline);
        cubic.Keys[0].OutTangent = new Vector4(4, 0, 0, 0);
        var step = PropertyTrack.For<AnimatedProbe, double>(static p => p.Double)
            .Key(0, 5).Key(1, 6).Interpolate(AnimationInterpolation.Step);
        Entry<On>(animator, cubic, step);
        Play<On>(animator);

        animator.Advance(0.5f);

        Assert.Equal(0.5f, probe.Single, 1e-5f);
        Assert.Equal(5, probe.Double);
    }

    /// <summary>Numbers mix by weight during a fade; stepped values switch at the half.</summary>
    [Fact]
    public void CrossFadeBlendsNumbersAndSwitchesStepsAtTheHalf()
    {
        var (_, animator, probe) = Rig();
        Entry<On>(animator, Single(10), PropertyTrack.For<AnimatedProbe, int>(static p => p.Int).Key(0, 10));
        Entry<Other>(animator, Single(20), PropertyTrack.For<AnimatedProbe, int>(static p => p.Int).Key(0, 20));
        Play<On>(animator);
        animator.Advance(0.1f);
        Play<Other>(animator, 1);

        animator.Advance(0.25f);
        Assert.Equal(12.5f, probe.Single, 1e-4f);
        Assert.Equal(10, probe.Int);
        animator.Advance(0.25f);
        Assert.Equal(15, probe.Single, 1e-4f);
        Assert.Equal(20, probe.Int);
        animator.Advance(1);
        Assert.Equal(20, probe.Single, 1e-4f);
    }

    /// <summary>A property one side of a fade does not drive blends with its own value and is then restored.</summary>
    [Fact]
    public void UndrivenPropertiesAreRestored()
    {
        var (_, animator, probe) = Rig();
        probe.Single = 2;
        probe.Int = 3;
        Entry<On>(animator, Single(10), PropertyTrack.For<AnimatedProbe, int>(static p => p.Int).Key(0, 10));
        Entry<Other>(animator);
        Play<On>(animator);
        animator.Advance(0.1f);
        Assert.Equal(10, probe.Single);

        Play<Other>(animator, 1);
        animator.Advance(0.75f);
        Assert.Equal(4, probe.Single, 1e-4f);
        Assert.Equal(3, probe.Int);
        animator.Advance(1);
        Assert.Equal(2, probe.Single);

        // What a script wrote in between is what comes back next time.
        probe.Single = 5;
        Play<On>(animator);
        animator.Advance(0.1f);
        animator.Stop();
        Assert.Equal(5, probe.Single);
        Assert.Equal(3, probe.Int);
    }

    /// <summary>Interrupting a fade starts from the values on show.</summary>
    [Fact]
    public void AnInterruptedFadeDoesNotJump()
    {
        var (_, animator, probe) = Rig();
        Entry<On>(animator, Single(10));
        Entry<Other>(animator, Single(20));
        Play<On>(animator);
        animator.Advance(0.1f);
        Play<Other>(animator, 1);
        animator.Advance(0.5f);
        Play<On>(animator, 1);

        animator.Advance(0.5f);

        Assert.Equal(12.5f, probe.Single, 1e-4f);
    }

    sealed class Weighted : AnimatorComponent
    {
        AnimationClipPlayer? one;
        AnimationClipPlayer? two;

        protected override void Evaluate(float deltaTime, AnimationPose pose)
        {
            one ??= CreatePlayer<On>()!;
            two ??= CreatePlayer<Other>()!;
            one.Advance(deltaTime);
            two.Advance(deltaTime);
            AddProperties(one, 0.25f);
            AddProperties(two, 0.75f);
        }
    }

    /// <summary>A graph animator drives several players by weight.</summary>
    [Fact]
    public void OverridesMixPlayersByWeight()
    {
        var root = new Node { Name = "Model" };
        var animator = new Weighted();
        var probe = new AnimatedProbe();
        root.AddComponent(animator);
        root.AddComponent(probe);
        Entry<On>(animator, Single(4));
        Entry<Other>(animator, Single(8));
        Play<On>(animator);

        animator.Advance(0.1f);

        Assert.Equal(7, probe.Single, 1e-4f);
    }

    /// <summary>A track reaches its slot's node or a humanoid bone, however deep.</summary>
    [Fact]
    public void SlotsAndBonesChooseTheNode()
    {
        var (names, parents) = Tree("0:Hips 1:Spine 2:Neck 3:Head 2:LeftArm 3:LeftForeArm 4:LeftHand 2:RightArm "
            + "3:RightForeArm 4:RightHand 1:LeftUpLeg 2:LeftLeg 3:LeftFoot 1:RightUpLeg 2:RightLeg 3:RightFoot");
        var skeleton = Skeleton(names, parents);
        var (root, animator) = Scene(skeleton);
        Assert.True(skeleton.IsHumanoid);
        var lamp = new Node { Name = "Lamp" };
        root.Children[0].Children.Add(lamp);
        lamp.AddComponent(AnimationSlotComponent.Of<Lamp>());
        var onLamp = new AnimatedProbe();
        lamp.AddComponent(onLamp);
        var onHips = new AnimatedProbe();
        root.Children[0].AddComponent(onHips);
        Entry<On>(animator, Single(4).On<Lamp>(), Single(6).On(HumanoidBone.Hips));
        Play<On>(animator);

        animator.Advance(0.1f);

        Assert.Equal(4, onLamp.Single);
        Assert.Equal(6, onHips.Single);
    }

    /// <summary>Time follows the clip: the same loop, speed and events timing, and the properties' length alone.
    /// </summary>
    [Fact]
    public void PlaysInLockstepAndLoops()
    {
        var (_, animator, probe) = Rig();
        var entry = Entry<On>(animator, Single(0).Key(2, 20));
        entry.PropertiesInstance!.Duration = 2;
        entry.ClipInstance = Clip((0, AnimationTarget.Position, AnimationInterpolation.Linear, [0f, 1f],
            [0, 0, 0, 0, 0, 0]));
        entry.Speed = 2;
        Play<On>(animator);

        animator.Advance(0.75f);
        Assert.Equal(5, probe.Single, 1e-4f);

        entry.ClipInstance = null;
        Assert.True(animator.Play<On>(restart: true));
        animator.Advance(1.25f);
        Assert.Equal(5, probe.Single, 1e-4f);
    }

    /// <summary>Editing keys or a track's member while playing shows on the next frame.</summary>
    [Fact]
    public void LiveEditsApply()
    {
        var (_, animator, probe) = Rig();
        var track = Single(4);
        Entry<On>(animator, track);
        Play<On>(animator);
        animator.Advance(0.1f);

        track.Keys[0].Value = new Vector4(9, 0, 0, 0);
        animator.Advance(0.1f);
        Assert.Equal(9, probe.Single);

        track.Member = nameof(AnimatedProbe.Double);
        animator.Advance(0.1f);
        Assert.Equal(1, probe.Single);
        Assert.Equal(9, probe.Double);
    }

    /// <summary>A missing member or component type is logged once and the other tracks still play.</summary>
    [Fact]
    public void BrokenTracksAreReportedOnce()
    {
        var (_, animator, probe) = Rig();
        var missing = new PropertyTrack
        {
            ComponentType = TypeRegistry.GetIdOrThrow(typeof(AnimatedProbe)),
            Member = "Gone",
            Keys = [new PropertyKey()],
        };
        var unknown = new PropertyTrack
        {
            ComponentType = Guid.NewGuid(),
            Member = "Single",
            Keys = [new PropertyKey()],
        };
        var absent = new PropertyTrack
        {
            ComponentType = TypeRegistry.GetIdOrThrow(typeof(LightComponent)),
            Member = nameof(LightComponent.Intensity),
            Keys = [new PropertyKey()],
        };
        var keyless = new PropertyTrack { ComponentType = missing.ComponentType, Member = "Single" };
        var entry = Entry<On>(animator, missing, unknown, absent, keyless, Single(4));
        Play<On>(animator);
        var warnings = new Errors();
        using var factory = new LoggerFactory([warnings]);
        Log.Configure(factory);
        try
        {
            animator.Advance(0.1f);
            animator.Advance(0.1f);
        }
        finally
        {
            Log.Configure(NullLoggerFactory.Instance);
        }

        Assert.Equal(4, probe.Single);
        Assert.Equal(3, warnings.Messages.Count);
        Assert.Contains(warnings.Messages,
            static m => m.Contains("is not on the target node", StringComparison.Ordinal));
        Assert.Contains(warnings.Messages, m => m.Contains("AnimatedProbe.Gone", StringComparison.Ordinal)
            && m.Contains(entry.PropertiesInstance!.Id.ToString(), StringComparison.Ordinal));
        Assert.Equal(2, entry.PropertiesInstance!.Validate().Count);
    }

    /// <summary>Tracks name components by TypeId, so a renamed class keeps working.</summary>
    [Fact]
    public void ComponentsAreFoundByTypeIdNotName()
    {
        var track = Single(4);

        Assert.Equal(new Guid("0e1d5a0d-9a57-4c3e-9a0b-2b2f4f4a9c11"), track.ComponentType);
        Assert.Equal("Single", track.Member);
    }

    /// <summary>The builder refuses what cannot be animated.</summary>
    [Fact]
    public void TheBuilderRejectsNonProperties()
    {
        Assert.Throws<ArgumentException>(static () => PropertyTrack.For<AnimatedProbe, float>(static p => p.Single * 2));
        Assert.Throws<ArgumentException>(static () => PropertyTrack.For<AnimatedProbe, float>(static p => p.Two.X));
    }

    /// <summary>Engine components come with typed accessors; ignored and unsupported members are not offered.</summary>
    [Fact]
    public void MembersAreListed()
    {
        var light = PropertyMembers.Of(typeof(LightComponent)).Select(static m => m.Name).ToList();
        Assert.Contains(nameof(LightComponent.Intensity), light);
        Assert.Contains(nameof(Component.IsActive), light);
        Assert.Contains(nameof(LightComponent.Type), light);
        Assert.NotNull(PropertyMembers.Find(typeof(ModelComponent), nameof(ModelComponent.Color)));
        Assert.NotNull(PropertyMembers.Find(typeof(CameraComponent), nameof(CameraComponent.FieldOfViewDegrees)));

        var probe = PropertyMembers.Of(typeof(AnimatedProbe)).Select(static m => m.Name).ToList();
        Assert.DoesNotContain(nameof(AnimatedProbe.Text), probe);
        Assert.DoesNotContain(nameof(AnimatedProbe.Hidden), probe);
    }

    // Private, so the generator skips it.
    [TypeId("5a3f8b0d-1f0e-4f7e-9d55-0a6c2e8b7d21")]
    sealed class Unreachable : Component
    {
        public Vector3 Offset { get; set; }
    }

    /// <summary>A component without generated accessors is read by reflection.</summary>
    [Fact]
    public void ReflectionCoversTypesTheGeneratorSkips()
    {
        var (root, animator, _) = Rig();
        var component = new Unreachable();
        root.AddComponent(component);
        Entry<On>(animator, PropertyTrack.For<Unreachable, Vector3>(static c => c.Offset).Key(0, Vector3.One));
        Play<On>(animator);

        animator.Advance(0.1f);

        Assert.Equal(Vector3.One, component.Offset);
    }

    /// <summary>An asset and its tracks survive saving.</summary>
    [Fact]
    public void AssetsRoundTrip()
    {
        var asset = new PropertyAnimationAsset { Duration = 3 };
        var track = asset.Add(Single(4).On<Lamp>().Interpolate(AnimationInterpolation.CubicSpline));
        track.Keys[0].InTangent = Vector4.One;
        asset.Add(Single(1).On(HumanoidBone.Head));

        var loaded = Assert.IsType<PropertyAnimationAsset>(Serializer.LoadData<DataAsset>(
            Serializer.Serialize<DataAsset>(asset)));

        Assert.Equal(3, loaded.Duration);
        var copy = loaded.Tracks[0];
        Assert.Equal(track.ComponentType, copy.ComponentType);
        Assert.Equal(track.Member, copy.Member);
        Assert.Equal(track.Slot!.AssetId, copy.Slot!.AssetId);
        Assert.Equal(AnimationInterpolation.CubicSpline, copy.Interpolation);
        Assert.Equal(new Vector4(4, 0, 0, 0), copy.Keys[0].Value);
        Assert.Equal(Vector4.One, copy.Keys[0].InTangent);
        Assert.Equal(HumanoidBone.Head, loaded.Tracks[1].Bone);

        var set = new AnimationSetAsset();
        set.Add(new AnimationSetEntry { Key = new(Guid.NewGuid()), Properties = new(asset.Id) });
        Assert.Empty(set.Validate());
        var reloaded = Assert.IsType<AnimationSetAsset>(Serializer.LoadData<DataAsset>(
            Serializer.Serialize<DataAsset>(set)));
        Assert.Equal(asset.Id, reloaded.Entries[0].Properties!.AssetId);
    }

    /// <summary>Playing and fading allocate nothing once bound.</summary>
    [Fact]
    public void SteadyPlaybackAllocatesNothing()
    {
        var (_, animator, _) = Rig();
        Entry<On>(animator, Single(1).Key(1, 2),
            PropertyTrack.For<AnimatedProbe, AnimatedProbe.Mood>(static p => p.Feeling)
                .Key(0, AnimatedProbe.Mood.Angry),
            PropertyTrack.For<AnimatedProbe, Color>(static p => p.Tint).Key(0, Color.White),
            PropertyTrack.For<AnimatedProbe, Quaternion>(static p => p.Turn).Key(0, Quaternion.Identity));
        Entry<Other>(animator, Single(3));
        Play<On>(animator);
        animator.Advance(0.1f);
        Play<Other>(animator, 100);
        for (var i = 0; i < 100; i++)
        {
            animator.Advance(0.01f);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            animator.Advance(0.01f);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    sealed class Errors : ILogger, ILoggerProvider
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
}
