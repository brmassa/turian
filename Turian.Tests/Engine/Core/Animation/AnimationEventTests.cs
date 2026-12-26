using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks which markers playback raises, and how they are delivered.</summary>
[Collection(SerialTests.Name)]
public partial class AnimationEventTests
{
    [TypeId("397f2204-17d7-4d57-87e3-90430dba4988")]
    internal sealed class Step : IAnimationEventKey;

    [TypeId("6baf40f5-5fdd-456f-937b-7e88f7cb5fec")]
    sealed class Walking : IAnimationKey;

    [TypeId("f726f967-b840-4fc9-8a43-f6320a60c569")]
    sealed class Waving : IAnimationKey;

    static (AnimatorComponent Animator, List<float> Times, AnimationSetEntry Entry) Rig(params float[] markers)
    {
        var (_, animator) = Scene(Skeleton(["a"], [-1]));
        var set = new AnimationSetAsset();
        var entry = Add<Walking>(set, markers);
        animator.Animations = set;
        var times = new List<float>();
        animator.EventRaised += e => times.Add(e.Time);
        return (animator, times, entry);
    }

    static AnimationSetEntry Add<TKey>(AnimationSetAsset set, params float[] markers)
        where TKey : class, IAnimationKey
    {
        var entry = new AnimationSetEntry
        {
            Key = new(TypeRegistry.GetIdOrThrow(typeof(TKey))),
            ClipInstance = Hold(0, 1),
            FadeSeconds = 0,
        };
        entry.Events.AddRange(markers.Select(AnimationEventMarker.Of<Step>));
        return set.Add(entry);
    }

    static void Expect(List<float> times, params float[] expected)
    {
        Assert.Equal(expected, times);
        times.Clear();
    }

    /// <summary>Start, inner and end markers fire once per pass, across wraps and several loops.</summary>
    [Fact]
    public void LoopingForwardFiresEachMarkerOncePerPass()
    {
        var (animator, times, _) = Rig(1, 0.5f, 0);
        animator.Play<Walking>();

        animator.Advance(0);
        Expect(times);
        animator.Advance(0.5f);
        Expect(times, 0, 0.5f);
        animator.Advance(0.5f);
        Expect(times, 1);
        animator.Advance(0.25f);
        Expect(times, 0);
        animator.Advance(2);
        Expect(times, 0.5f, 1, 0, 0.5f, 1, 0);
        animator.Advance(0.75f);
        Expect(times, 0.5f, 1);
        animator.Advance(1);
        Expect(times, 0, 0.5f, 1);
    }

    /// <summary>Backwards playback fires in descending order, starting with the end marker.</summary>
    [Fact]
    public void BackwardsFiresInReverse()
    {
        var (animator, times, _) = Rig(0, 0.5f, 1);
        animator.Speed = -1;
        animator.Play<Walking>();

        animator.Advance(0.5f);
        Expect(times, 1, 0.5f);
        animator.Advance(0.5f);
        Expect(times, 0);
        animator.Advance(0.5f);
        Expect(times, 1, 0.5f);
    }

    /// <summary>A clip that does not loop raises each marker once, and a huge looping delta is capped.</summary>
    [Fact]
    public void EndsAndHugeDeltasAreBounded()
    {
        var (animator, times, entry) = Rig(0, 1);
        entry.Loop = false;
        animator.Play<Walking>();
        animator.Advance(5);
        animator.Advance(5);
        Expect(times, 0, 1);

        entry.Loop = true;
        animator.Play<Walking>(restart: true);
        animator.Advance(1000.5f);
        Assert.InRange(times.Count, 2, 34);
        Assert.Equal(0.5f, animator.Time, 1e-4f);
    }

    /// <summary>Scrubbing raises nothing, neither by setting the time nor by sampling.</summary>
    [Fact]
    public void ScrubbingRaisesNothing()
    {
        var (animator, times, _) = Rig(0, 0.5f);
        animator.Play<Walking>();
        animator.Sample(0.7f);
        animator.Time = 0.5f;
        animator.Advance(1);
        Expect(times);

        animator.Resume();
        animator.Advance(0.25f);
        Expect(times);
    }

    /// <summary>While cross-fading only the incoming clip raises.</summary>
    [Fact]
    public void OnlyTheIncomingClipRaises()
    {
        var (animator, _, _) = Rig(0.25f);
        Add<Waving>(animator.Animations!, 0.5f);
        var keys = new List<(Guid, float)>();
        animator.EventRaised += e => keys.Add((e.KeyId, e.Time));
        animator.Play<Walking>();
        animator.Advance(0.1f);

        animator.Play<Waving>(fadeSeconds: 2);
        animator.Advance(0.75f);

        Assert.Equal([(TypeRegistry.GetIdOrThrow(typeof(Waving)), 0.5f)], keys);
    }

    /// <summary>Listeners on the node see the posed skeleton and may stop or destroy the animator.</summary>
    [Fact]
    public void ListenersRunAfterThePoseAndMayStopOrDestroy()
    {
        var (animator, times, _) = Rig(0.1f, 0.2f);
        var listener = new Listener();
        animator.Node!.AddComponent(listener);
        listener.Heard = e =>
        {
            Assert.True(e.Is<Step>());
            Assert.Null(e.Asset);
            Assert.Equal(1, animator.Node.Children[0].Position.X, 1e-5f);
            animator.Stop();
        };
        animator.Play<Walking>();
        animator.Advance(0.5f);
        Expect(times, 0.1f, 0.2f);
        Assert.Equal(2, listener.Count);

        listener.Heard = _ => animator.DestroyImmediate();
        animator.Play<Walking>();
        animator.Advance(0.5f);
        Assert.Equal(3, listener.Count);
        Expect(times, 0.1f);
    }

    /// <summary>Steady playback with events, a listener and root motion allocates nothing.</summary>
    [Fact]
    public void EventDeliveryAllocatesNothing()
    {
        var (animator, _, _) = Rig(0.1f, 0.5f);
        var listener = new Listener();
        animator.Node!.AddComponent(listener);
        animator.RootMotionMode = RootMotionMode.Apply;
        var heard = 0;
        var (_, quiet) = Scene(Skeleton(["a"], [-1]));
        quiet.Animations = animator.Animations;
        quiet.Node!.AddComponent(new Listener());
        quiet.EventRaised += _ => heard++;
        quiet.RootMotionMode = RootMotionMode.Apply;
        quiet.Play<Walking>();
        for (var i = 0; i < 100; i++)
        {
            quiet.Advance(0.016f);
        }

        Assert.Equal(0, AllocationProbe.Minimum(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                quiet.Advance(0.016f);
            }
        }));
        Assert.True(heard > 0);
    }

    [TypeId("2899a215-2060-46f1-bed6-ea4b13f6381e")]
    internal sealed partial class Listener : Component, IAnimationEventListener
    {
        [JsonIgnore]
        public Action<AnimationEvent>? Heard { get; set; }

        [JsonIgnore]
        public int Count { get; private set; }

        public void OnAnimationEvent(in AnimationEvent e)
        {
            Count++;
            Heard?.Invoke(e);
        }
    }

    /// <summary>An event is matched by either form of its identity, and a step without length has one empty pass.
    /// </summary>
    [Fact]
    public void EventsAndStepsMatchTheirEdges()
    {
        var (animator, _, _) = Rig();
        var id = TypeRegistry.GetIdOrThrow(typeof(Step));
        var raised = new AnimationEvent(animator, id, null, Guid.Empty, 0);
        Assert.True(raised.Is<Step>());
        Assert.True(raised.Is(new AnimationEventAsset { Id = id }));
        Assert.False(raised.Is(new AnimationEventAsset { Id = Guid.NewGuid() }));

        Span<(float From, float To)> passes = stackalloc (float, float)[AnimationStep.MaxPasses];
        Assert.Equal(1, new AnimationStep(1, 1).Split(0, true, passes));
        Assert.Equal((0f, 0f), passes[0]);
        Assert.Equal(1, new AnimationStep(1, 5).Split(2, false, passes));
        Assert.Equal((1f, 2f), passes[0]);
    }
}
