using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks moving poses between skeletons that differ in axes, units, bone rolls and rest pose.</summary>
public class AnimationRetargeterTests
{
    const string humanoid = "0:Armature 1:Hips 2:Spine 3:Head 3:LeftShoulder 4:LeftArm 5:LeftForeArm 6:LeftHand "
        + "3:RightShoulder 4:RightArm 5:RightForeArm 6:RightHand 2:LeftUpLeg 3:LeftLeg 4:LeftFoot "
        + "2:RightUpLeg 3:RightLeg 4:RightFoot";

    static readonly (string Bone, string Child)[] limbs =
    [
        ("LeftArm", "LeftForeArm"), ("LeftForeArm", "LeftHand"), ("RightArm", "RightForeArm"),
        ("RightForeArm", "RightHand"), ("LeftUpLeg", "LeftLeg"), ("LeftLeg", "LeftFoot"), ("RightUpLeg", "RightLeg"),
        ("RightLeg", "RightFoot"), ("Hips", "Spine"), ("Spine", "Head"),
    ];

    // Model space is Y up with the character facing +Z before `facing`; arms hang `armDrop` radians below a T-pose.
    internal static SkeletonAsset Humanoid(float unit, Quaternion armature, Quaternion facing, float armDrop, int rolls,
        float height = 1)
    {
        var (names, parents) = Tree(humanoid);
        var down = new Vector3(MathF.Cos(armDrop), -MathF.Sin(armDrop), 0);
        var positions = new Dictionary<string, Vector3>
        {
            ["Hips"] = new(0, 1, 0),
            ["Spine"] = new(0, 1.2f, 0),
            ["Head"] = new(0, 1.7f, 0),
        };
        foreach (var (side, sign) in new[] { ("Left", 1f), ("Right", -1f) })
        {
            var mirrored = new Vector3(down.X * sign, down.Y, 0);
            var shoulder = new Vector3(0.1f * sign, 1.5f, 0);
            var arm = shoulder + new Vector3(0.1f * sign, 0, 0);
            positions[side + "Shoulder"] = shoulder;
            positions[side + "Arm"] = arm;
            positions[side + "ForeArm"] = arm + (mirrored * 0.3f);
            positions[side + "Hand"] = arm + (mirrored * 0.55f);
            positions[side + "UpLeg"] = new(0.1f * sign, 1, 0);
            positions[side + "Leg"] = new(0.1f * sign, 0.5f, 0);
            positions[side + "Foot"] = new(0.1f * sign, 0, 0);
        }

        var random = new Random(rolls);
        var scale = new Vector3(1 / unit);
        var globals = new Transform[names.Length];
        var rest = new Transform[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var roll = Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 6,
                random.NextSingle() * 6);
            globals[i] = i == 0
                ? new Transform { Orientation = armature, Scale = scale }
                : new Transform
                {
                    Position = Vector3.Transform(positions[names[i]] * height, facing),
                    Orientation = roll,
                    Scale = scale,
                };
            rest[i] = parents[i] < 0 ? globals[i] : globals[i].RemoveParent(globals[parents[i]]);
        }

        return Skeleton(names, parents, rest);
    }

    static Transform[] Globals(SkeletonAsset skeleton, AnimationPose pose)
    {
        var globals = new Transform[pose.Count];
        for (var i = 0; i < pose.Count; i++)
        {
            var parent = skeleton.Parents[i];
            globals[i] = parent < 0 ? pose[i] : pose[i].AddParent(globals[parent]);
        }

        return globals;
    }

    static Vector3 Direction(SkeletonAsset skeleton, Transform[] globals, string bone, string child) =>
        Vector3.Normalize(globals[skeleton.Names.IndexOf(child)].Position
            - globals[skeleton.Names.IndexOf(bone)].Position);

    /// <summary>Limbs point the same way in body space and the hips travel in proportion to their height.</summary>
    [Fact]
    public void HumanoidsAgreeInModelSpace()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var source = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = Humanoid(100, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), turn, 0.8f, 2, 2);
        var from = new AnimationPose(source.Names.Count);
        from.Reset(source);
        var rest = Globals(source, from);

        // Raise one arm, bend one knee and crouch.
        foreach (var (bone, delta) in new[]
                 {
                     ("LeftArm", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.9f)),
                     ("RightUpLeg", Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.6f)),
                 })
        {
            var node = source.Names.IndexOf(bone);
            var parent = Globals(source, from)[source.Parents[node]].Orientation;
            from.Orientations[node] = Quaternion.Inverse(parent) * delta * rest[node].Orientation;
            from.Driven[node] = true;
        }

        var hips = source.Names.IndexOf("Hips");
        var travel = new Vector3(0, -0.2f, 0.3f);
        var moved = rest[hips] with { Position = rest[hips].Position + travel };
        from.Positions[hips] = moved.RemoveParent(rest[source.Parents[hips]]).Position;
        from.Driven[hips] = true;
        var to = new AnimationPose(target.Names.Count);
        to.Reset(target);
        var targetRest = Globals(target, to);

        AnimationRetargeter.For(source, target).Apply(from, to);

        var expected = Globals(source, from);
        var actual = Globals(target, to);
        foreach (var (bone, child) in limbs)
        {
            var wanted = Vector3.Transform(Direction(source, expected, bone, child), turn);
            Assert.True(Vector3.Distance(wanted, Direction(target, actual, bone, child)) < 1e-3f, bone);
        }

        var travelled = actual[hips].Position - targetRest[hips].Position;
        Assert.True(Vector3.Distance(Vector3.Transform(travel, turn) * 2, travelled) < 1e-3f, $"{travelled}");
    }

    /// <summary>
    /// One rig in two sizes shares joint turns even when the clip's file rests in a posed frame, as files holding
    /// only an animation do.
    /// </summary>
    [Fact]
    public void SameRigIgnoresAPosedSourceRest()
    {
        var source = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1, 2);
        var hand = source.Names.IndexOf("LeftHand");
        var fist = Quaternion.Normalize(source.Rest[hand].Orientation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 2));
        source.Rest[hand] = source.Rest[hand] with { Orientation = fist };
        var hips = source.Names.IndexOf("Hips");
        var from = new AnimationPose(source.Names.Count);
        from.Reset(source);
        from.Positions[hips] += new Vector3(0, -0.2f, 0);
        from.Driven[hand] = from.Driven[hips] = true;
        var to = new AnimationPose(target.Names.Count);
        to.Reset(target);

        AnimationRetargeter.For(source, target).Apply(from, to);

        Assert.Equal(fist, to.Orientations[hand]);
        Assert.Equal(target.Rest[hand].Position, to.Positions[hand]);
        Assert.True(Vector3.Distance(from.Positions[hips] * 2, to.Positions[hips]) < 1e-4f);
    }

    /// <summary>A file that converts axes and units above the hips stands like one that does not.</summary>
    [Fact]
    public void SameRigIgnoresExporterNodesAboveTheHips()
    {
        var source = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var flip = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        source.Names.Insert(0, "Axes");
        source.Parents.Insert(0, -1);
        source.Rest.Insert(0, new Transform { Orientation = Quaternion.Inverse(flip) });
        for (var i = 1; i < source.Parents.Count; i++)
        {
            source.Parents[i]++;
        }

        source.Rest[1] = source.Rest[1] with { Orientation = flip, Scale = new Vector3(100) };
        var hips = source.Names.IndexOf("Hips");
        source.Rest[hips] = source.Rest[hips] with { Position = source.Rest[hips].Position / 100 };
        source.Humanoid = [.. HumanoidMapper.Detect(source.Names, source.Parents)];
        for (var i = hips + 1; i < source.Rest.Count; i++)
        {
            source.Rest[i] = source.Rest[i] with { Position = source.Rest[i].Position / 100 };
        }

        var from = new AnimationPose(source.Names.Count);
        from.Reset(source);
        Array.Fill(from.Driven, true);
        var to = new AnimationPose(target.Names.Count);
        to.Reset(target);
        var rest = Globals(target, to);

        AnimationRetargeter.For(source, target).Apply(from, to);

        var posed = Globals(target, to);
        for (var i = 0; i < rest.Length; i++)
        {
            Assert.True(Vector3.Distance(rest[i].Position, posed[i].Position) < 1e-3f, target.Names[i]);
        }
    }

    /// <summary>Skeletons that are not humanoid exchange the tracks of equally named nodes.</summary>
    [Fact]
    public void OtherRigsMatchByName()
    {
        var source = Skeleton(["a", "b"], [-1, 0]);
        var target = Skeleton(["x", "b"], [-1, 0]);
        var from = new AnimationPose(2);
        from.Reset(source);
        from.Positions[1] = Vector3.One;
        from.Driven[0] = from.Driven[1] = true;
        var to = new AnimationPose(2);
        to.Reset(target);

        var map = AnimationRetargeter.For(source, target);
        map.Apply(from, to);

        Assert.Same(map, AnimationRetargeter.For(source, target));
        Assert.False(map.IsDirect);
        Assert.Equal([false, true], to.Driven);
        Assert.Equal(Vector3.One, to.Positions[1]);
        Assert.True(AnimationRetargeter.For(source, Skeleton(["a", "b"], [-1, 0])).IsDirect);
    }

    /// <summary>
    /// A clip from a file that rests in a posed frame reaches another rig wrong, and right once its skeleton reads
    /// that pose from the same character in its modelling pose.
    /// </summary>
    [Fact]
    public void ReferencePoseFixesAPosedRest()
    {
        var clean = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        var target = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0.8f, 2, 2);
        var posed = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        foreach (var bone in (string[])["Spine", "Head", "LeftHand"])
        {
            var node = posed.Names.IndexOf(bone);
            posed.Rest[node] = posed.Rest[node] with
            {
                Orientation = Quaternion.Normalize(
                    posed.Rest[node].Orientation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f)),
            };
        }

        var hips = posed.Names.IndexOf("Hips");
        var standing = posed.Rest[hips].Position;
        posed.Rest[hips] = posed.Rest[hips] with { Position = standing - (Vector3.UnitY * 0.3f) };

        Transform[] Retarget(SkeletonAsset source, bool holdCleanPose)
        {
            var from = new AnimationPose(source.Names.Count);
            from.Reset(source);
            if (holdCleanPose)
            {
                for (var i = 0; i < from.Count; i++)
                {
                    from[i] = clean.Rest[i];
                    from.Driven[i] = true;
                }
            }

            var to = new AnimationPose(target.Names.Count);
            to.Reset(target);
            AnimationRetargeter.For(source, target).Apply(from, to);
            return Globals(target, to);
        }

        float Error(Transform[] a, Transform[] b) => a.Zip(b).Max(static pair =>
            Vector3.Distance(pair.First.Position, pair.Second.Position)
            + (1 - MathF.Abs(Quaternion.Dot(pair.First.Orientation, pair.Second.Orientation))));

        var expected = Retarget(clean, true);
        Assert.True(Error(expected, Retarget(posed, true)) > 0.05f);

        var fixedUp = Skeleton(posed.Names, posed.Parents, posed.Rest);
        fixedUp.PoseRest = AnimationRetargeter.ReferenceRest(fixedUp, clean);

        Assert.True(Error(expected, Retarget(fixedUp, true)) < 1e-3f);
        Assert.Equal(posed.Rest, fixedUp.Rest);
        Assert.True(Vector3.Distance(standing, fixedUp.PoseRest[hips].Position) < 1e-4f);
        // A part the clip never keys still holds the file's own pose.
        var untracked = Retarget(fixedUp, false);
        var head = target.Names.IndexOf("Head");
        Assert.True(MathF.Abs(Quaternion.Dot(expected[head].Orientation, untracked[head].Orientation)) < 0.999f);
    }

    /// <summary>A skeleton reads its reference pose when loaded; itself or a missing one leaves its own rest.</summary>
    [Fact]
    public void ReferencePoseResolvesAtLoad()
    {
        using var rig = new SkinnedModelRig();
        var reference = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0, 1);
        reference.Id = Guid.NewGuid();
        SkeletonAsset Posed(Guid? pose)
        {
            var skeleton = Humanoid(1, Quaternion.Identity, Quaternion.Identity, 0.5f, 3);
            skeleton.Id = Guid.NewGuid();
            skeleton.ReferencePose = new AssetReference<SkeletonAsset>(pose ?? skeleton.Id);
            rig.Register(skeleton);
            return SkeletonAsset.Resolve(rig.Database, skeleton.Id)!;
        }

        var waiting = Posed(reference.Id);
        Assert.Equal(waiting.Rest, waiting.PoseRest);
        rig.Register(reference);
        var loaded = Posed(reference.Id);
        var hand = loaded.Names.IndexOf("LeftHand");

        Assert.Equal(reference.Rest[hand].Orientation, loaded.PoseRest[hand].Orientation);
        Assert.NotEqual(reference.Rest[hand].Orientation, loaded.Rest[hand].Orientation);
        var self = Posed(null);
        Assert.Equal(self.Rest, self.PoseRest);
        Assert.Null(Serializer.LoadData<SkeletonAsset>(Serializer.Serialize<Asset>(Skeleton(["a"], [-1])))!.ReferencePose);
    }
}
