namespace Turian.Engine.Core;

public sealed partial class AnimationRetargeter
{
    // The nodes whose own rest is turned away from the reference pose: the source holds them there even untracked.
    static bool[] Posed(SkeletonAsset skeleton)
    {
        var posed = new bool[skeleton.Names.Count];
        for (var i = 0; i < posed.Length; i++)
        {
            posed[i] = MathF.Abs(Quaternion.Dot(skeleton.Rest[i].Orientation, skeleton.PoseRest[i].Orientation)) < 0.9999f;
        }

        return posed;
    }

    /// <summary>
    /// Builds <paramref name="skeleton"/>'s rest in the pose <paramref name="reference"/> rests in: orientations of
    /// equally named nodes, own offsets and scales, and the reference's hip position scaled by the leg lengths.
    /// </summary>
    internal static Transform[] ReferenceRest(SkeletonAsset skeleton, SkeletonAsset reference)
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < reference.Names.Count; i++)
        {
            names.TryAdd(reference.Names[i], i);
        }

        var rest = skeleton.Rest.ToArray();
        for (var i = 0; i < rest.Length; i++)
        {
            if (names.TryGetValue(skeleton.Names[i], out var other))
            {
                rest[i] = rest[i] with { Orientation = reference.Rest[other].Orientation };
            }
        }

        MoveHips(skeleton, reference, rest);
        return rest;
    }

    // In model space, because the two files may differ in units above the hips.
    static void MoveHips(SkeletonAsset skeleton, SkeletonAsset reference, Transform[] rest)
    {
        if (!skeleton.IsHumanoid || !reference.IsHumanoid)
        {
            return;
        }

        var own = Globals(skeleton.Parents, skeleton.Rest);
        var others = Globals(reference.Parents, reference.Rest);
        var length = LegLength(skeleton, own);
        var otherLength = LegLength(reference, others);
        if (!(length > 0 && otherLength > 0))
        {
            return;
        }

        var hips = Node(skeleton, HumanoidBone.Hips);
        var position = others[Node(reference, HumanoidBone.Hips)].Position * (length / otherLength);
        var parent = skeleton.Parents[hips];
        if (parent >= 0)
        {
            var above = Globals(skeleton.Parents, rest)[parent];
            position = Vector3.Transform(position - above.Position, Quaternion.Inverse(above.Orientation)) / above.Scale;
        }

        rest[hips] = rest[hips] with { Position = position };
    }
}
