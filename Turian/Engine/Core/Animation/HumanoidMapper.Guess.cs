namespace Turian.Engine.Core;

public static partial class HumanoidMapper
{
    // One detection run: the parts set by hand are fixed first and the rest is guessed around them.
    sealed class Guesser
    {
        const string rigifyRoot = RigifyPrefix + "spine";

        readonly IReadOnlyList<string> names;
        readonly IReadOnlyList<int> parents;
        readonly (string Name, int Side)[] keys;
        readonly int[] bones = new int[Enum.GetValues<HumanoidBone>().Length];
        readonly bool[] isFixed;
        readonly HashSet<int> taken = [];
        readonly int rigify = -1;

        public Guesser(IReadOnlyList<string> names, IReadOnlyList<int> parents,
            IReadOnlyList<HumanoidBoneOverride> overrides)
        {
            this.names = names;
            this.parents = parents;
            keys = [.. names.Select(static name => Normalize(name))];
            for (var i = 0; rigify < 0 && i < keys.Length; i++)
            {
                rigify = Plain(i).SequenceEqual(rigifyRoot) ? i : -1;
            }

            // A whole Rigify rig also has control bones with plain names such as "hips"; only these move the mesh.
            for (var i = 0; rigify >= 0 && i < keys.Length; i++)
            {
                keys[i] = Plain(i).StartsWith(RigifyPrefix, StringComparison.Ordinal) ? keys[i] : (string.Empty, 0);
            }

            Array.Fill(bones, -1);
            isFixed = new bool[bones.Length];
            Fix(overrides);
        }

        void Fix(IReadOnlyList<HumanoidBoneOverride> overrides)
        {
            foreach (var (bone, node) in overrides.Select(static item => (item.Bone, item.Node)))
            {
                var index = string.IsNullOrEmpty(node) ? -1 : IndexOf(node);
                if (index >= 0 || string.IsNullOrEmpty(node))
                {
                    bones[(int)bone] = index;
                    isFixed[(int)bone] = true;
                }
            }

            taken.UnionWith(bones.Where(static node => node >= 0));
        }

        public int[] Run()
        {
            Trunk();
            for (var side = -1; side <= 1; side += 2)
            {
                Leg(side);
                Arm(side);
                Fingers(side);
            }

            return bones;
        }

        ReadOnlySpan<char> Plain(int node) => names[node].AsSpan(names[node].LastIndexOf(':') + 1);

        int IndexOf(string name)
        {
            for (var i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        int Get(HumanoidBone bone) => bones[(int)bone];

        void Set(HumanoidBone bone, int node)
        {
            if (!isFixed[(int)bone] && !taken.Contains(node))
            {
                bones[(int)bone] = node;
            }
        }

        int Find(int side, int under, params ReadOnlySpan<string> aliases)
        {
            foreach (var alias in aliases)
            {
                for (var i = 0; i < keys.Length; i++)
                {
                    if (keys[i].Side == side && keys[i].Name == alias && !taken.Contains(i)
                        && (under < 0 || Descends(parents, i, under)))
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        // A missing required parent searches the whole rig, so an incomplete guess still shows what it recognises.
        void Assign(HumanoidBone bone, int side, HumanoidBone parent, params ReadOnlySpan<string> aliases)
        {
            var under = Get(parent);
            if (under < 0 && !required.Contains(parent))
            {
                return;
            }

            var node = Find(side, under, aliases);
            // Rigify's own bones hang the limbs beside the spine instead of under it.
            Set(bone, node < 0 && rigify >= 0 ? Find(side, -1, aliases) : node);
        }

        void Trunk()
        {
            Set(HumanoidBone.Hips, Find(0, -1, "hips", "pelvis", "hip"));
            if (Get(HumanoidBone.Hips) < 0)
            {
                Set(HumanoidBone.Hips, rigify);
            }

            var hips = Get(HumanoidBone.Hips);
            var head = Find(0, hips, "head");
            Set(HumanoidBone.Head, head < 0 && rigify >= 0 && hips == rigify ? RigifyHead() : head);
            if (hips >= 0 && Get(HumanoidBone.Head) >= 0)
            {
                Spine(hips, Get(HumanoidBone.Head));
            }
        }

        // Rigify numbers one chain from the hips to the head, so the head is its last bone.
        int RigifyHead()
        {
            for (var i = names.Count - 1; i >= 0; i--)
            {
                if (Plain(i).StartsWith(rigifyRoot + ".", StringComparison.Ordinal) && Descends(parents, i, rigify))
                {
                    return i;
                }
            }

            return -1;
        }

        void Spine(int hips, int head)
        {
            var spine = Chain(hips, head);
            var neck = Get(HumanoidBone.Neck);
            if (neck >= 0)
            {
                spine.RemoveAll(node => node == neck || Descends(parents, node, neck));
            }
            else if (!isFixed[(int)HumanoidBone.Neck])
            {
                SplitNeck(spine);
            }

            if (spine.Count > 0)
            {
                Set(HumanoidBone.Spine, spine[0]);
            }

            if (spine.Count > 1)
            {
                Set(HumanoidBone.Chest, spine[spine.Count / 2]);
            }

            if (spine.Count > 2)
            {
                Set(HumanoidBone.UpperChest, spine[^1]);
            }
        }

        // The spine nodes between the hips and the head, lowest first, taking a named neck on the way.
        List<int> Chain(int hips, int head)
        {
            var spine = new List<int>();
            for (var node = parents[head]; node >= 0 && node != hips; node = parents[node])
            {
                if (keys[node] is ("neck" or "neck1", 0))
                {
                    Set(HumanoidBone.Neck, node);
                }
                else if (IsMiddleSpine(node))
                {
                    spine.Insert(0, node);
                }
            }

            return spine;
        }

        bool IsMiddleSpine(int node) => keys[node].Side == 0 && IsSpine(keys[node].Name);

        static bool IsArmRoot((string Name, int Side) key) =>
            key is ("shoulder" or "clavicle" or "upperarm", not 0);

        // Without a named neck, the chain above the bone the arms branch from is neck.
        void SplitNeck(List<int> spine)
        {
            var top = -1;
            for (var i = 0; i < keys.Length; i++)
            {
                if (IsArmRoot(keys[i]))
                {
                    top = Math.Max(top, BranchOf(spine, i));
                }
            }

            // With the arms beside the spine, only Rigify's own human tells: two neck bones below the head.
            if (top < 0 && rigify >= 0 && spine.Count > 3)
            {
                top = spine.Count - 3;
            }

            if (top >= 0 && top < spine.Count - 1)
            {
                Set(HumanoidBone.Neck, spine[top + 1]);
                spine.RemoveRange(top + 1, spine.Count - top - 1);
            }
        }

        // The position in the spine of the node's nearest ancestor there, or -1.
        int BranchOf(List<int> spine, int node)
        {
            for (node = parents[node]; node >= 0; node = parents[node])
            {
                if (spine.IndexOf(node) is var index and >= 0)
                {
                    return index;
                }
            }

            return -1;
        }

        void Leg(int side)
        {
            HumanoidBone Sided(HumanoidBone left, HumanoidBone right) => side < 0 ? left : right;

            var upper = Sided(HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg);
            var lower = Sided(HumanoidBone.LeftLowerLeg, HumanoidBone.RightLowerLeg);
            var foot = Sided(HumanoidBone.LeftFoot, HumanoidBone.RightFoot);
            Assign(upper, side, HumanoidBone.Hips, "upperleg", "upleg", "thigh");
            Assign(lower, side, upper, "lowerleg", "leg", "calf", "shin");
            Assign(foot, side, lower, "foot");
            Assign(Sided(HumanoidBone.LeftToes, HumanoidBone.RightToes), side, foot, "toes", "toebase", "toe", "ball");
        }

        void Arm(int side)
        {
            HumanoidBone Sided(HumanoidBone left, HumanoidBone right) => side < 0 ? left : right;

            var chest = Get(HumanoidBone.UpperChest) >= 0 ? HumanoidBone.UpperChest
                : Get(HumanoidBone.Chest) >= 0 ? HumanoidBone.Chest
                : HumanoidBone.Spine;
            var shoulder = Sided(HumanoidBone.LeftShoulder, HumanoidBone.RightShoulder);
            var upper = Sided(HumanoidBone.LeftUpperArm, HumanoidBone.RightUpperArm);
            var lower = Sided(HumanoidBone.LeftLowerArm, HumanoidBone.RightLowerArm);
            Assign(shoulder, side, chest, "shoulder", "clavicle");
            Assign(upper, side, Get(shoulder) < 0 ? chest : shoulder, "upperarm", "arm");
            Assign(lower, side, upper, "lowerarm", "forearm");
            Assign(Sided(HumanoidBone.LeftHand, HumanoidBone.RightHand), side, lower, "hand", "wrist", "palm", "fist");
        }

        void Fingers(int side)
        {
            var metacarpal = Find(side, -1, "thumbmetacarpal") >= 0;
            for (var finger = 0; finger < 5; finger++)
            {
                Finger(side, finger, metacarpal);
            }
        }

        void Finger(int side, int finger, bool metacarpal)
        {
            var parent = side < 0 ? HumanoidBone.LeftHand : HumanoidBone.RightHand;
            var thumb = (int)(side < 0 ? HumanoidBone.LeftThumb1 : HumanoidBone.RightThumb1);
            var name = finger switch { 0 => "thumb", 1 => "index", 2 => "middle", 3 => "ring", _ => "little" };
            var other = finger == 4 ? "pinky" : name;
            for (var joint = 0; joint < 3; joint++)
            {
                var bone = (HumanoidBone)(thumb + (finger * 3) + joint);
                var segment = Segment(finger == 0 && metacarpal, joint);
                var number = (joint + 1).ToString(CultureInfo.InvariantCulture);
                Assign(bone, side, parent, "hand" + name + number, "hand" + other + number, name + number,
                    other + number, name + segment, other + segment);
                parent = bone;
            }
        }

        // VRM names a thumb that starts at the metacarpal one segment lower than the other fingers.
        static string Segment(bool fromMetacarpal, int joint) => (joint, fromMetacarpal) switch
        {
            (0, true) => "metacarpal",
            (1, true) => "proximal",
            (0, _) => "proximal",
            (1, _) => "intermediate",
            _ => "distal",
        };
    }
}
