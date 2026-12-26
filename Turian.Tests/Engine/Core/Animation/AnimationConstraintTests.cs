using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks what constraints do to a character after its animation, and that nothing of it adds up.</summary>
[Collection(SerialTests.Name)]
public class AnimationConstraintTests
{
    const float dt = 1f / 60;

    // Runs the update phase the way the game loop does.
    static Action<float> Loop(Node root, IPhysicsQueries? physics = null)
    {
        var services = new ServiceCollection();
        if (physics is not null)
        {
            services.AddSingleton(physics);
        }

        root.Awake(null, services.BuildServiceProvider());
        var scenes = Substitute.For<ISceneManager>();
        scenes.PersistentRoot.Returns(root);
        scenes.LoadedScenes.Returns([]);
        var system = new AnimationSystem(scenes);
        return seconds => system.Run(GameLoopPhase.Update, new LoopTime(0, seconds, seconds, 0));
    }

    static Node Add(Node parent, Vector3 position, string name = "node")
    {
        var node = new Node { Name = name, Position = position };
        parent.Children.Add(node);
        return node;
    }

    // An arm along X in a turned and scaled parent, bent a little towards Y.
    static (Node Root, Node Upper, Node Lower, Node Hand) Arm(float bend = 0.05f)
    {
        var root = new Node { Orientation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.3f, 0.2f), Scale = new(2) };
        var upper = Add(root, new(1, 0, 0));
        var lower = Add(upper, new(1, bend, 0));
        return (root, upper, lower, Add(lower, new(1, -bend, 0)));
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    /// <summary>The hand reaches the target with its bones' lengths and own facing kept, from any start.</summary>
    [Theory]
    [InlineData(0.05f)]
    [InlineData(0f)]
    [InlineData(-0.6f)]
    public void TwoBoneIkReachesTheTarget(float bend)
    {
        var (root, upper, lower, hand) = Arm(bend);
        var target = Add(root, new(1.4f, 0.8f, 0.7f));
        var ik = new TwoBoneIkComponent { Tip = hand, Target = target };
        root.AddComponent(ik);
        var facing = hand.GlobalTransform.Orientation;
        var length = Vector3.Distance(upper.GlobalTransform.Position, lower.GlobalTransform.Position);
        var run = Loop(root);

        for (var i = 0; i < 5; i++)
        {
            run(dt);
            Near(target.GlobalTransform.Position, hand.GlobalTransform.Position);
        }

        Assert.Equal(1, MathF.Abs(Quaternion.Dot(facing, hand.GlobalTransform.Orientation)), 1e-4f);
        Assert.Equal(length, Vector3.Distance(upper.GlobalTransform.Position, lower.GlobalTransform.Position), 1e-4f);
        ik.RotationWeight = 1;
        run(dt);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(target.GlobalTransform.Orientation,
            hand.GlobalTransform.Orientation)), 1e-4f);
    }

    /// <summary>The elbow points at the pole, and a target out of reach is only pointed at.</summary>
    [Fact]
    public void TwoBoneIkFollowsThePoleAndStretches()
    {
        var (root, upper, lower, hand) = Arm();
        var target = Add(root, new(2.2f, 0, 0));
        var pole = Add(root, new(1.5f, 0, 5));
        root.AddComponent(new TwoBoneIkComponent { Tip = hand, Target = target, Pole = pole });
        var run = Loop(root);

        run(dt);
        var elbow = lower.GlobalTransform.RemoveParent(root.GlobalTransform).Position;
        Assert.True(elbow.Z > 0.5f, $"the elbow is at {elbow}");
        Assert.Equal(0, elbow.Y, 1e-3f);

        target.Position = new(1, 50, 0);
        run(dt);
        var reach = hand.GlobalTransform.Position - upper.GlobalTransform.Position;
        Near(Vector3.Normalize(target.GlobalTransform.Position - upper.GlobalTransform.Position),
            Vector3.Normalize(reach));
        Assert.InRange(reach.Length(), 3.9f, 4.01f);
    }

    /// <summary>A half weight goes half way in every frame, and no weight, or no component, leaves the pose.</summary>
    [Fact]
    public void WeightsDoNotAddUpOverFrames()
    {
        var (root, _, _, hand) = Arm(0.5f);
        var start = hand.GlobalTransform.Position;
        var target = Add(root, new(2, 1, 0));
        var ik = new TwoBoneIkComponent { Tip = hand, Target = target, Weight = 0.5f };
        root.AddComponent(ik);
        var run = Loop(root);

        for (var i = 0; i < 10; i++)
        {
            run(dt);
            Near((start + target.GlobalTransform.Position) / 2, hand.GlobalTransform.Position);
        }

        ik.Weight = 0;
        run(dt);
        Near(start, hand.GlobalTransform.Position, 1e-5f);
        ik.Weight = 1;
        run(dt);
        ik.IsActive = false;
        run(dt);
        Near(start, hand.GlobalTransform.Position, 1e-5f);
    }

    /// <summary>What a script does to an adjusted node is not taken back.</summary>
    [Fact]
    public void NodesMovedByOthersAreLeftAlone()
    {
        var (root, _, _, hand) = Arm(0.5f);
        var target = Add(root, new(2, 1, 0));
        var ik = new TwoBoneIkComponent { Tip = hand, Target = target };
        root.AddComponent(ik);
        var run = Loop(root);
        run(dt);

        hand.Position = new(0.7f, 0, 0);
        ik.IsActive = false;
        run(dt);

        Assert.Equal(new Vector3(0.7f, 0, 0), hand.Position);
    }

    static (Node Root, AnimatorComponent Animator, SkeletonAsset Skeleton) Character(int rolls = 3)
    {
        var skeleton = AnimationRetargeterTests.Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0.5f, rolls);
        var (root, animator) = Scene(skeleton);
        root.Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.9f);
        // A clip that drives nothing binds the skeleton.
        animator.Play(new AnimationClipAsset { Duration = 1, SkeletonInstance = skeleton });
        return (root, animator, skeleton);
    }

    /// <summary>The head of any rig faces the target, stays within its limit and settles back without one.</summary>
    [Fact]
    public void LookAtTurnsTheHead()
    {
        var (root, animator, _) = Character();
        var target = Add(root, new(1.5f, 2, 2), "target");
        var look = new LookAtComponent { Target = target, SettleSeconds = 0 };
        root.AddComponent(look);
        var run = Loop(root);
        animator.Advance(0);
        var head = animator.GetBone(HumanoidBone.Head)!;
        var rest = head.GlobalTransform.Orientation;
        var ahead = Vector3.Transform(root.GlobalTransform.Forward, Quaternion.Inverse(rest));

        run(dt);
        var wanted = Vector3.Normalize(target.GlobalTransform.Position - head.GlobalTransform.Position);
        Near(wanted, Vector3.Transform(ahead, head.GlobalTransform.Orientation), 2e-2f);

        look.MaxAngle = 10;
        run(dt);
        var turned = Vector3.Transform(ahead, head.GlobalTransform.Orientation);
        Assert.Equal(10, MathF.Acos(Vector3.Dot(turned, root.GlobalTransform.Forward)) * 180 / MathF.PI, 0.1f);

        look.Target = null;
        look.SettleSeconds = 0.1f;
        run(0.05f);
        var left = Vector3.Transform(ahead, head.GlobalTransform.Orientation);
        Assert.InRange(MathF.Acos(Vector3.Dot(left, root.GlobalTransform.Forward)) * 180 / MathF.PI, 4, 8);
        run(5);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(rest, head.GlobalTransform.Orientation)), 1e-4f);
    }

    /// <summary>The neck takes its share of the turn, the head ends at the whole turn, and no weight undoes both.</summary>
    [Fact]
    public void LookAtSharesTheTurnWithTheNeck()
    {
        var (root, animator, skeleton) = Character();
        skeleton.Humanoid[(int)HumanoidBone.Neck] = skeleton.Parents[skeleton.Humanoid[(int)HumanoidBone.Head]];
        var target = Add(root, new(5, 1.6f, 0), "target");
        var look = new LookAtComponent { Target = target, SettleSeconds = 0, MaxAngle = 50, NeckShare = 0.4f };
        root.AddComponent(look);
        var run = Loop(root);
        animator.Advance(0);
        var head = animator.GetBone(HumanoidBone.Head)!;
        var neck = animator.GetBone(HumanoidBone.Neck)!;
        var (headRest, neckRest) = (head.GlobalTransform.Orientation, neck.GlobalTransform.Orientation);

        run(dt);
        Assert.Equal(20, Degrees(neckRest, neck), 0.1f);
        Assert.Equal(50, Degrees(headRest, head), 0.1f);

        look.Weight = 0;
        run(dt);
        Assert.Equal(0, Degrees(neckRest, neck), 0.1f);
        Assert.Equal(0, Degrees(headRest, head), 0.1f);

        static float Degrees(Quaternion from, Node node)
        {
            var turn = Quaternion.Inverse(from) * node.GlobalTransform.Orientation;
            return 2 * MathF.Atan2(new Vector3(turn.X, turn.Y, turn.Z).Length(), MathF.Abs(turn.W)) * 180 / MathF.PI;
        }
    }

    /// <summary>Any node can look, along its own axis.</summary>
    [Fact]
    public void LookAtTurnsAnyNode()
    {
        var root = new Node();
        var lamp = Add(root, new(0, 1, 0));
        var target = Add(root, new(3, 1, 0));
        root.AddComponent(new LookAtComponent
        {
            Bone = lamp,
            Target = target,
            Axis = Vector3.UnitY,
            MaxAngle = 180,
            SettleSeconds = 0,
        });

        Loop(root)(dt);

        Near(Vector3.UnitX, Vector3.Transform(Vector3.UnitY, lamp.GlobalTransform.Orientation));
    }

    // Ground given by a height and normal at each place; the character's own collider and a trigger are hit first.
    static IPhysicsQueries GroundOf(Node root, Func<Vector3, float> height, Vector3 normal)
    {
        var physics = Substitute.For<IPhysicsQueries>();
        var floor = new Node();
        physics.RaycastAll(default, default, default).ReturnsForAnyArgs(call =>
        {
            var (ray, most) = (call.Arg<Ray>(), call.Arg<float>());
            var distance = ray.Origin.Y - height(ray.Origin);
            var own = new PhysicsHit(root.Children[0], ray.Origin, Vector3.UnitX, 0.01f);
            var zone = new PhysicsHit(floor, ray.Origin, Vector3.UnitY, 0.02f) { IsTrigger = true };
            return distance >= 0 && distance <= most
                ? [own, zone, new PhysicsHit(floor, ray.GetPoint(distance), normal, distance)]
                : [own, zone];
        });
        return physics;
    }

    /// <summary>On a slope both feet stand on the ground with their soles along it, and the hips follow the lower.</summary>
    [Fact]
    public void FeetStandOnASlope()
    {
        var (root, animator, _) = Character();
        animator.Advance(0);
        const float slope = 0.8f;
        var feet = new FootPlacementComponent { SettleSeconds = 0 };
        root.AddComponent(feet);
        var normal = Vector3.Normalize(new Vector3(-slope, 1, 0));
        var run = Loop(root, GroundOf(root, static at => at.X * slope, normal));
        Node[] ends = [animator.GetBone(HumanoidBone.LeftFoot)!, animator.GetBone(HumanoidBone.RightFoot)!];
        var before = Array.ConvertAll(ends, static end => end.GlobalTransform);
        var hips = animator.GetBone(HumanoidBone.Hips)!;
        var height = hips.GlobalTransform.Position.Y;

        for (var frame = 0; frame < 3; frame++)
        {
            run(dt);
            for (var i = 0; i < 2; i++)
            {
                var now = ends[i].GlobalTransform;
                Near(before[i].Position with { Y = before[i].Position.X * slope }, now.Position, 5e-3f);
                var sole = Vector3.Transform(Vector3.Transform(Vector3.UnitY,
                    Quaternion.Inverse(before[i].Orientation)), now.Orientation);
                Near(normal, sole);
            }

            Assert.Equal(height + before.Min(static end => end.Position.X * slope), hips.GlobalTransform.Position.Y,
                1e-3f);
        }

        feet.Weight = 0;
        run(dt);
        Near(before[0].Position, ends[0].GlobalTransform.Position, 1e-4f);
    }

    /// <summary>Without ground in reach, or without physics, the animation shows as it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FeetWithoutGroundKeepTheirPose(bool hasPhysics)
    {
        var (root, animator, _) = Character();
        animator.Advance(0);
        root.AddComponent(new FootPlacementComponent());
        var foot = animator.GetBone(HumanoidBone.LeftFoot)!;
        var before = foot.GlobalTransform.Position;

        Loop(root, hasPhysics ? GroundOf(root, static _ => -9, Vector3.UnitY) : null)(dt);

        Near(before, foot.GlobalTransform.Position);
    }

    static (Node Root, Node[] Chain, SpringBoneComponent Spring) Hair()
    {
        var root = new Node();
        var first = Add(root, new(0, 2, 0));
        var second = Add(first, new(0, -0.3f, 0));
        var third = Add(second, new(0, -0.3f, 0));
        var spring = new SpringBoneComponent();
        first.AddComponent(spring);
        return (root, [first, second, third], spring);
    }

    /// <summary>A chain that loses a node, or has no weight for a while, goes on from its animated shape.</summary>
    [Fact]
    public void SpringBonesStartAgain()
    {
        var (root, chain, spring) = Hair();
        spring.Gravity = new(60, 0, 0);
        var run = Loop(root);
        run(0.1f);
        run(0.1f);
        Assert.True(chain[1].GlobalTransform.Position.X > 0.01f);

        spring.Weight = 0;
        run(dt);
        Near(new(0, 1.7f, 0), chain[1].GlobalTransform.Position);

        spring.Weight = 1;
        run(dt);
        chain[2].DestroyImmediate();
        run(dt);
        run(0.1f);
        run(0.1f);
        Assert.True(chain[1].GlobalTransform.Position.X > 0.01f);
    }

    /// <summary>A chain at rest stays, trails a moving character, keeps its lengths and comes back.</summary>
    [Theory]
    [InlineData(0.004f)]
    [InlineData(0.016f)]
    [InlineData(0.1f)]
    public void SpringBonesTrailAndSettle(float frame)
    {
        var (root, chain, _) = Hair();
        var run = Loop(root);
        run(frame);
        Near(new(0, 1.4f, 0), chain[2].GlobalTransform.Position);

        var trailed = 0f;
        for (var time = 0f; time < 0.5f; time += frame)
        {
            root.Position += new Vector3(4 * frame, 0, 0);
            run(frame);
            trailed = Math.Max(trailed, root.Position.X - chain[2].GlobalTransform.Position.X);
            Assert.Equal(0.3f, Vector3.Distance(chain[1].GlobalTransform.Position, chain[2].GlobalTransform.Position),
                1e-4f);
        }

        Assert.InRange(trailed, 0.05f, 0.6f);
        for (var time = 0f; time < 4; time += frame)
        {
            run(frame);
        }

        Near(root.Position + new Vector3(0, 1.4f, 0), chain[2].GlobalTransform.Position, 5e-3f);
    }

    /// <summary>Gravity bends a chain, a collider holds it off, and a reset puts it back at once.</summary>
    [Fact]
    public void SpringBonesFallAndCollide()
    {
        var (root, chain, spring) = Hair();
        spring.Gravity = new(60, 0, 0);
        var ball = Add(root, new(0.45f, 1.6f, 0));
        var collider = new SpringColliderComponent { Radius = 0.3f, Length = new(0, 0.2f, 0), IsActive = false };
        ball.AddComponent(collider);
        root.AddComponent(new AnimatorComponent());
        var run = Loop(root);
        for (var i = 0; i < 300; i++)
        {
            run(dt);
        }

        var free = chain[1].GlobalTransform.Position.X;
        Assert.True(free > 0.15f, $"hung at {free}");

        collider.IsActive = true;
        for (var i = 0; i < 300; i++)
        {
            run(dt);
        }

        Assert.True(chain[1].GlobalTransform.Position.X < free - 0.02f, "the collider did not hold the chain");
        spring.Gravity = default;
        collider.IsActive = false;
        spring.Reset();
        run(dt);
        Near(new(0, 1.4f, 0), chain[2].GlobalTransform.Position, 1e-3f);
    }

    /// <summary>Steady constraints allocate nothing.</summary>
    [Fact]
    public void SteadyConstraintsAllocateNothing()
    {
        var (root, _, _, hand) = Arm(0.5f);
        var target = Add(root, new(2, 1, 0));
        var ik = new TwoBoneIkComponent { Tip = hand, Target = target };
        var look = new LookAtComponent { Bone = hand, Target = target };
        var spring = new SpringBoneComponent { Root = Add(hand, Vector3.UnitX) };
        root.AddComponent(ik);
        root.AddComponent(look);
        root.AddComponent(spring);
        AnimationConstraintComponent[] all = [ik, look, spring];

        Assert.Equal(0, AllocationProbe.Minimum(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                foreach (var constraint in all)
                {
                    constraint.Restore();
                    constraint.Evaluate(dt);
                }
            }
        }));
    }

    /// <summary>A constraint without its nodes, or whose root is gone, and an inactive node change nothing.</summary>
    [Fact]
    public void ConstraintsWithoutTheirNodesDoNothing()
    {
        var (root, upper, _, hand) = Arm();
        var gone = Add(root, Vector3.UnitX, "gone");
        var spring = new SpringBoneComponent { Root = gone };
        root.AddComponent(spring);
        root.AddComponent(new TwoBoneIkComponent { Tip = hand });
        var idle = Add(root, Vector3.UnitY, "idle");
        idle.AddComponent(new TwoBoneIkComponent { Tip = hand, Target = gone });
        var run = Loop(root);
        idle.IsActive = false;
        gone.DestroyImmediate();
        var before = upper.Transform;

        run(dt);
        spring.Root = null;
        root.IsActive = false;
        run(dt);

        Assert.Equal(before, upper.Transform);
    }
}
