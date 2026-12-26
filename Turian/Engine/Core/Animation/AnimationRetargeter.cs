using System.Buffers;

namespace Turian.Engine.Core;

/// <summary>
/// Moves poses of one skeleton onto another. It is immutable and shared by every animator that plays between the
/// same two skeletons.
/// </summary>
[PublicAPI]
public sealed partial class AnimationRetargeter
{
    static readonly ConditionalWeakTable<SkeletonAsset,
        ConditionalWeakTable<SkeletonAsset, AnimationRetargeter>> cache = [];

    // Spine and head are absent: a hunched character keeps its own posture.
    static readonly HumanoidBone[][] limbs =
    [
        [HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm],
        [HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand],
        [HumanoidBone.LeftHand, HumanoidBone.LeftMiddle1, HumanoidBone.LeftIndex1],
        [HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm],
        [HumanoidBone.RightLowerArm, HumanoidBone.RightHand],
        [HumanoidBone.RightHand, HumanoidBone.RightMiddle1, HumanoidBone.RightIndex1],
        [HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg],
        [HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot],
        [HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg],
        [HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot],
    ];

    readonly SkeletonAsset source;
    readonly SkeletonAsset target;

    // The source node each target node follows, or -1 to stay at rest.
    readonly int[] map;

    // Source nodes resting away from their reference pose.
    readonly bool[] posed = [];

    // Humanoid only: a mapped node's global orientation is pre * animated source global * post.
    readonly bool humanoid;
    readonly Quaternion pre;
    readonly Quaternion[] post = [];
    readonly int sourceHips;
    readonly int targetHips = -1;
    readonly Vector3 sourceHipsRest;
    readonly Vector3 targetHipsRest;
    readonly float hipRatio;

    AnimationRetargeter(SkeletonAsset source, SkeletonAsset target)
    {
        this.source = source;
        this.target = target;
        map = new int[target.Names.Count];
        Array.Fill(map, -1);
        if (IsSameSkeleton(source, target))
        {
            IsDirect = true;
            return;
        }

        var sourceRest = Globals(source.Parents, source.PoseRest);
        var targetRest = Globals(target.Parents, target.PoseRest);
        AttachLooseLimbs(Globals(target.Parents, target.Rest));
        if (order.Length == 0 && SharesRig(sourceRest, targetRest))
        {
            sameRig = true;
            sourceHips = Node(source, HumanoidBone.Hips);
            targetHips = Node(target, HumanoidBone.Hips);
            hipRatio = LegLength(target, targetRest) / LegLength(source, sourceRest);
            targetHipsParent = ParentRest(target, targetHips);
            MapByName();
            KeepBelowHips();
            return;
        }

        if (BodyFrames(sourceRest, targetRest) is not var (sourceFrame, targetFrame))
        {
            MapByName();
            return;
        }

        humanoid = true;
        posed = Posed(source);
        pre = Quaternion.Normalize(targetFrame * Quaternion.Inverse(sourceFrame));
        post = MapHumanoid(sourceRest, targetRest);
        sourceHips = Node(source, HumanoidBone.Hips);
        targetHips = Node(target, HumanoidBone.Hips);
        sourceHipsRest = sourceRest[sourceHips].Position;
        targetHipsRest = targetRest[targetHips].Position;
        var sourceHeight = HipHeight(source, sourceRest, sourceFrame);
        var targetHeight = HipHeight(target, targetRest, targetFrame);
        hipRatio = sourceHeight > 0 && targetHeight > 0 ? targetHeight / sourceHeight : 1;
    }

    static bool IsSameSkeleton(SkeletonAsset source, SkeletonAsset target) =>
        ReferenceEquals(source, target)
        || (source.Names.SequenceEqual(target.Names) && source.Parents.SequenceEqual(target.Parents)
            && source.Rest.SequenceEqual(target.Rest));

    static Transform ParentRest(SkeletonAsset skeleton, int node) =>
        skeleton.Parents[node] < 0
            ? Transform.Identity
            : Globals(skeleton.Parents, skeleton.Rest)[skeleton.Parents[node]];

    // Null unless both are humanoids whose rest poses give their body axes.
    (Quaternion Source, Quaternion Target)? BodyFrames(Transform[] sourceRest, Transform[] targetRest) =>
        source.IsHumanoid && target.IsHumanoid
        && BodyFrame(source, sourceRest) is { } sourceFrame
        && BodyFrame(target, targetRest) is { } targetFrame
            ? (sourceFrame, targetFrame)
            : null;

    // Maps the humanoid bones both rigs have, and returns each mapped node's turn after the source's.
    Quaternion[] MapHumanoid(Transform[] sourceRest, Transform[] targetRest)
    {
        var alignment = Align(sourceRest, targetRest);
        var turns = new Quaternion[map.Length];
        for (var bone = 0; bone < target.Humanoid.Count; bone++)
        {
            var node = target.Humanoid[bone];
            var from = Node(source, (HumanoidBone)bone);
            if (node < 0 || from < 0)
            {
                continue;
            }

            map[node] = from;
            turns[node] = Quaternion.Normalize(Quaternion.Inverse(sourceRest[from].Orientation)
                * Quaternion.Inverse(pre) * alignment[node] * targetRest[node].Orientation);
        }

        return turns;
    }

    /// <summary>Gets a value indicating whether both skeletons are the same, so no conversion is needed.</summary>
    public bool IsDirect { get; }

    /// <summary>Gets the shared map from one skeleton to another.</summary>
    /// <param name="source">The skeleton clips are authored for.</param>
    /// <param name="target">The skeleton being animated.</param>
    /// <returns>The map.</returns>
    public static AnimationRetargeter For(SkeletonAsset source, SkeletonAsset target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var targets = cache.GetValue(source, static _ => []);
        return targets.TryGetValue(target, out var existing)
            ? existing
            : targets.GetValue(target, key => new AnimationRetargeter(source, key));
    }

    /// <summary>Writes the nodes that <paramref name="from"/> drives onto <paramref name="to"/>.</summary>
    /// <param name="from">A pose of the source skeleton.</param>
    /// <param name="to">A pose of the target skeleton, at rest.</param>
    public void Apply(AnimationPose from, AnimationPose to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (IsDirect)
        {
            to.CopyFrom(from);
        }
        else if (humanoid)
        {
            ApplyHumanoid(from, to);
        }
        else if (sameRig)
        {
            ApplySameRig(from, to);
        }
        else
        {
            ApplyByName(from, to);
        }
    }

    void ApplyByName(AnimationPose from, AnimationPose to)
    {
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] >= 0 && from.Driven[map[i]])
            {
                to[i] = from[map[i]];
                to.Driven[i] = true;
            }
        }
    }

    static int Node(SkeletonAsset skeleton, HumanoidBone bone) =>
        (int)bone < skeleton.Humanoid.Count ? skeleton.Humanoid[(int)bone] : -1;

    internal static Transform[] Globals(IReadOnlyList<int> parents, IReadOnlyList<Transform> rest)
    {
        var globals = new Transform[rest.Count];
        for (var i = 0; i < globals.Length; i++)
        {
            var parent = parents[i];
            globals[i] = parent < 0 ? rest[i] : rest[i].AddParent(globals[parent]);
        }

        return globals;
    }

    // Takes body axes (side towards the left, up, forward) to model space; null when the rest pose does not give them.
    internal static Quaternion? BodyFrame(SkeletonAsset skeleton, Transform[] rest)
    {
        var hips = Node(skeleton, HumanoidBone.Hips);
        var left = Node(skeleton, HumanoidBone.LeftUpperLeg);
        var right = Node(skeleton, HumanoidBone.RightUpperLeg);
        var leftFoot = Node(skeleton, HumanoidBone.LeftFoot);
        var rightFoot = Node(skeleton, HumanoidBone.RightFoot);
        if (hips < 0 || left < 0 || right < 0 || leftFoot < 0 || rightFoot < 0)
        {
            return null;
        }

        // Legs stand upright at rest even on characters whose head hangs forward.
        var up = Vector3.Normalize(rest[left].Position + rest[right].Position
            - rest[leftFoot].Position - rest[rightFoot].Position);
        var side = rest[left].Position - rest[right].Position;
        side = Vector3.Normalize(side - (up * Vector3.Dot(side, up)));
        var forward = Vector3.Cross(side, up);
        var basis = new Matrix4x4(side.X, side.Y, side.Z, 0, up.X, up.Y, up.Z, 0,
            forward.X, forward.Y, forward.Z, 0, 0, 0, 0, 1);
        var frame = Quaternion.CreateFromRotationMatrix(basis);
        return float.IsFinite(frame.LengthSquared()) ? frame : null;
    }

    static float HipHeight(SkeletonAsset skeleton, Transform[] rest, Quaternion frame)
    {
        var up = Vector3.Transform(Vector3.UnitY, frame);
        var hips = rest[Node(skeleton, HumanoidBone.Hips)].Position;
        var height = 0f;
        foreach (var bone in (ReadOnlySpan<HumanoidBone>)
                 [HumanoidBone.LeftFoot, HumanoidBone.RightFoot, HumanoidBone.LeftToes, HumanoidBone.RightToes])
        {
            var node = Node(skeleton, bone);
            if (node >= 0)
            {
                height = Math.Max(height, Vector3.Dot(hips - rest[node].Position, up));
            }
        }

        return height;
    }

    internal static Quaternion Arc(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Vector3.Dot(from, to);
        if (!float.IsFinite(dot))
        {
            return Quaternion.Identity;
        }

        if (dot < -0.9999f)
        {
            var axis = Vector3.Cross(MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1 + dot));
    }

    // The model-space turn of each target node's rest that makes its limbs point the way the source's do.
    Quaternion[] Align(Transform[] sourceRest, Transform[] targetRest)
    {
        var next = LimbDirections(sourceRest);
        var leftFoot = Node(target, HumanoidBone.LeftFoot);
        var rightFoot = Node(target, HumanoidBone.RightFoot);
        var alignment = new Quaternion[map.Length];
        for (var i = 0; i < alignment.Length; i++)
        {
            // Feet rest flat on the ground in every rig, so the leg's correction stops above them.
            var parent = target.Parents[i];
            alignment[i] = parent < 0 || i == leftFoot || i == rightFoot ? Quaternion.Identity : alignment[parent];
            if (next[i] is var (child, direction))
            {
                var current = Vector3.Transform(targetRest[child].Position - targetRest[i].Position, alignment[i]);
                alignment[i] = Quaternion.Normalize(Arc(current, direction) * alignment[i]);
            }
        }

        return alignment;
    }

    // Per target node, the child its limb points at and where the source's counterpart points.
    (int Target, Vector3 Direction)?[] LimbDirections(Transform[] sourceRest)
    {
        var next = new (int Target, Vector3 Direction)?[map.Length];
        foreach (var limb in limbs)
        {
            var node = Node(target, limb[0]);
            var from = Node(source, limb[0]);
            if (node >= 0 && from >= 0)
            {
                next[node] = LimbDirection(limb, sourceRest, from);
            }
        }

        return next;
    }

    // The first of the limb's child bones both rigs have.
    (int Target, Vector3 Direction)? LimbDirection(HumanoidBone[] limb, Transform[] sourceRest, int from)
    {
        foreach (var child in limb.AsSpan(1))
        {
            var targetChild = Node(target, child);
            var sourceChild = Node(source, child);
            if (targetChild >= 0 && sourceChild >= 0)
            {
                return (targetChild,
                    Vector3.Transform(sourceRest[sourceChild].Position - sourceRest[from].Position, pre));
            }
        }

        return null;
    }

    void ApplyHumanoid(AnimationPose from, AnimationPose to)
    {
        var sources = ArrayPool<Transform>.Shared.Rent(from.Count);
        var moved = ArrayPool<bool>.Shared.Rent(from.Count);
        var globals = ArrayPool<Transform>.Shared.Rent(map.Length);
        SourceGlobals(from, sources, moved);
        for (var step = 0; step < map.Length; step++)
        {
            var i = order.Length > 0 ? order[step] : step;
            var parent = target.Parents[i];
            var above = parent < 0 ? Transform.Identity : globals[parent];
            var local = Placed(i, above, globals);
            var follows = map[i] >= 0 && moved[map[i]];
            if (follows)
            {
                local = Follow(i, local, sources, above);
            }

            if (follows || IsLoose(i))
            {
                to[i] = local;
                to.Driven[i] = true;
            }

            globals[i] = local.AddParent(above);
        }

        ArrayPool<Transform>.Shared.Return(sources);
        ArrayPool<bool>.Shared.Return(moved);
        ArrayPool<Transform>.Shared.Return(globals);
    }

    // The source's model-space transforms, and which of its nodes are away from the reference pose.
    void SourceGlobals(AnimationPose from, Transform[] sources, bool[] moved)
    {
        for (var i = 0; i < from.Count; i++)
        {
            var parent = source.Parents[i];
            sources[i] = parent < 0 ? from[i] : from[i].AddParent(sources[parent]);
            moved[i] = from.Driven[i] || posed[i] || (parent >= 0 && moved[parent]);
        }
    }

    // The node's place turned with its source node, the hips moved as far as the source's travelled.
    Transform Follow(int i, Transform place, Transform[] sources, Transform above)
    {
        var orientation = Quaternion.Normalize(pre * sources[map[i]].Orientation * post[i]);
        var local = place with { Orientation = Quaternion.Inverse(above.Orientation) * orientation };
        if (i != targetHips)
        {
            return local;
        }

        var travel = Vector3.Transform(sources[sourceHips].Position - sourceHipsRest, pre) * hipRatio;
        var offset = targetHipsRest + travel - above.Position;
        return local with { Position = Vector3.Transform(offset, Quaternion.Inverse(above.Orientation)) / above.Scale };
    }

    void MapByName()
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < source.Names.Count; i++)
        {
            names.TryAdd(source.Names[i], i);
        }

        for (var i = 0; i < map.Length; i++)
        {
            map[i] = names.GetValueOrDefault(target.Names[i], -1);
        }
    }
}
