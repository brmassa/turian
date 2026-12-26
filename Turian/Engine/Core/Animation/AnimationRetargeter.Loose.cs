namespace Turian.Engine.Core;

public sealed partial class AnimationRetargeter
{
    static readonly HumanoidBone[] trunk =
    [
        HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Chest, HumanoidBone.UpperChest, HumanoidBone.Neck,
        HumanoidBone.Head,
    ];

    // Limb roots with the bones they grow from, the nearest first.
    static readonly (HumanoidBone Limb, HumanoidBone[] From)[] roots =
    [
        (HumanoidBone.LeftUpperLeg, [HumanoidBone.Hips]),
        (HumanoidBone.RightUpperLeg, [HumanoidBone.Hips]),
        (HumanoidBone.LeftShoulder, [HumanoidBone.UpperChest, HumanoidBone.Chest, HumanoidBone.Spine]),
        (HumanoidBone.RightShoulder, [HumanoidBone.UpperChest, HumanoidBone.Chest, HumanoidBone.Spine]),
        (HumanoidBone.LeftUpperArm,
            [HumanoidBone.LeftShoulder, HumanoidBone.UpperChest, HumanoidBone.Chest, HumanoidBone.Spine]),
        (HumanoidBone.RightUpperArm,
            [HumanoidBone.RightShoulder, HumanoidBone.UpperChest, HumanoidBone.Chest, HumanoidBone.Spine]),
    ];

    // The target nodes in an order that puts the bone a loose one hangs from before it; empty when none is loose.
    int[] order = [];

    // For a loose node, the bone it hangs from and where its parent rests in that bone's axes; else -1.
    (int Bone, Transform Parent)[] hangs = [];

    bool IsLoose(int node) => hangs.Length > 0 && hangs[node].Bone >= 0;

    // The target node's rest under its parent, or for a loose one what keeps it on the bone it hangs from.
    Transform Placed(int node, Transform above, Transform[] globals) => IsLoose(node)
        ? target.Rest[node].AddParent(hangs[node].Parent.AddParent(globals[hangs[node].Bone])).RemoveParent(above)
        : target.Rest[node];

    // Rigify exports its limbs and face beside the spine, not under it, so nothing carries them with the body.
    void AttachLooseLimbs(Transform[] rest)
    {
        var bones = LooseLimbs();
        if (Array.TrueForAll(bones, static bone => bone < 0))
        {
            return;
        }

        for (var i = 0; i < bones.Length; i++)
        {
            if (bones[i] < 0 && IsStray(i))
            {
                bones[i] = Nearest(rest, rest[i].Position);
            }
        }

        hangs =
        [
            .. bones.Select((bone, node) => (bone, bone < 0 || target.Parents[node] < 0
                ? Transform.Identity
                : rest[target.Parents[node]].RemoveParent(rest[bone]))),
        ];
        order = [.. Enumerable.Range(0, map.Length).OrderBy(Depth)];
    }

    // Per target node, the bone a loose limb grows from, else -1.
    int[] LooseLimbs()
    {
        var bones = new int[map.Length];
        Array.Fill(bones, -1);
        foreach (var (limb, from) in roots)
        {
            var node = Node(target, limb);
            var bone = from.Select(part => Node(target, part)).FirstOrDefault(static index => index >= 0, -1);
            if (node >= 0 && bone >= 0 && !IsBelow(node, bone))
            {
                bones[node] = bone;
            }
        }

        return bones;
    }

    bool IsBelow(int node, int ancestor)
    {
        while (node >= 0 && node != ancestor)
        {
            node = target.Parents[node];
        }

        return node == ancestor;
    }

    // A Rigify bone outside the spine and the mapped parts, such as one of the face.
    bool IsStray(int node)
    {
        var parent = target.Parents[node];
        return IsRigify(node) && !target.Humanoid.Contains(node) && !(parent >= 0 && IsRigify(parent));

        bool IsRigify(int index) =>
            target.Names[index].StartsWith(HumanoidMapper.RigifyPrefix, StringComparison.Ordinal);
    }

    // The bone of the trunk whose length passes nearest to a place.
    int Nearest(Transform[] rest, Vector3 place)
    {
        int[] bones = [.. trunk.Select(bone => Node(target, bone)).Where(static node => node >= 0)];
        var nearest = bones[0];
        var least = float.MaxValue;
        for (var i = 0; i < bones.Length; i++)
        {
            var start = rest[bones[i]].Position;
            var line = rest[bones[Math.Min(i + 1, bones.Length - 1)]].Position - start;
            var along = line.LengthSquared() > 0
                ? Math.Clamp(Vector3.Dot(place - start, line) / line.LengthSquared(), 0, 1)
                : 0;
            var distance = Vector3.Distance(place, start + (line * along));
            if (distance <= least)
            {
                (nearest, least) = (bones[i], distance);
            }
        }

        return nearest;
    }

    int Depth(int node)
    {
        var depth = 0;
        for (; node >= 0; node = hangs[node].Bone >= 0 ? hangs[node].Bone : target.Parents[node])
        {
            depth++;
        }

        return depth;
    }
}
