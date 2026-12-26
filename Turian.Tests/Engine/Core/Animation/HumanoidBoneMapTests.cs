using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks body parts set by hand, incomplete guesses and Rigify names.</summary>
public class HumanoidBoneMapTests
{
    // The limbs hang under the spine, or beside it and before it as Rigify's own bones export; controls add the plain
    // names of the bones an animator drags.
    internal static (string[] Names, int[] Parents) Rigify(bool beside, bool controls = false)
    {
        static string Under(int depth, params string[] names) =>
            string.Join(' ', names.Select((name, i) => $"{depth + i}:DEF-{name}")) + " ";

        static string Arm(int depth, string side) => Under(depth, "shoulder" + side)
            + Under(depth + (depth > 1 ? 1 : 0), "upper_arm" + side, "upper_arm" + side + ".001", "forearm" + side,
                "hand" + side, "f_index.01" + side);

        static string Leg(int depth, string side) =>
            Under(depth, "thigh" + side, "thigh" + side + ".001", "shin" + side, "foot" + side, "toe" + side);

        var spine = Under(1, "spine", "spine.001", "spine.002", "spine.003");
        var neck = Under(5, "spine.004", "spine.005", "spine.006");
        var plain = controls ? "1:hips 2:chest 3:head 3:shoulder.L 3:shoulder.R 2:thigh.L " : string.Empty;
        return Tree(("0:rig " + plain + (beside
            ? Arm(1, ".L") + Arm(1, ".R") + Leg(1, ".L") + Leg(1, ".R") + Under(1, "jaw") + spine + neck
            : spine + Arm(5, ".L") + Arm(5, ".R") + neck + Under(8, "jaw") + Leg(2, ".L") + Leg(2, ".R"))).Trim());
    }

    static HumanoidBoneOverride Set(HumanoidBone bone, string node) => new() { Bone = bone, Node = node };

    static string? Name(string[] names, IReadOnlyList<int> bones, HumanoidBone bone) =>
        bones[(int)bone] < 0 ? null : names[bones[(int)bone]];

    /// <summary>A plain Rigify deform rig is a humanoid with no help.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RigifyIsDetected(bool beside, bool controls)
    {
        var (names, parents) = Rigify(beside, controls);

        var bones = HumanoidMapper.Detect(names, parents);

        Assert.NotEmpty(bones);
        Assert.Equal("DEF-spine", Name(names, bones, HumanoidBone.Hips));
        Assert.Equal("DEF-spine.001", Name(names, bones, HumanoidBone.Spine));
        Assert.Equal("DEF-spine.003", Name(names, bones, HumanoidBone.UpperChest));
        Assert.Equal("DEF-spine.004", Name(names, bones, HumanoidBone.Neck));
        Assert.Equal("DEF-spine.006", Name(names, bones, HumanoidBone.Head));
        Assert.Equal("DEF-upper_arm.R", Name(names, bones, HumanoidBone.RightUpperArm));
        Assert.Equal("DEF-thigh.L", Name(names, bones, HumanoidBone.LeftUpperLeg));
        Assert.Equal("DEF-f_index.01.L", Name(names, bones, HumanoidBone.LeftIndex1));
    }

    /// <summary>Setting the hips and head of an unrecognised spine chain finds everything else around them.</summary>
    [Fact]
    public void OverridesSeedTheGuess()
    {
        var (names, parents) = Rigify(false);
        names = [.. names.Select(static name => name.Replace("DEF-", "", StringComparison.Ordinal))];
        Assert.Empty(HumanoidMapper.Detect(names, parents));
        Assert.Contains(HumanoidBone.Hips, HumanoidMapper.Missing(HumanoidMapper.Guess(names, parents, [])));

        var bones = HumanoidMapper.Detect(names, parents,
            [Set(HumanoidBone.Hips, "spine"), Set(HumanoidBone.Head, "spine.006")]);

        Assert.NotEmpty(bones);
        Assert.Equal("spine.001", Name(names, bones, HumanoidBone.Spine));
        Assert.Equal("spine.004", Name(names, bones, HumanoidBone.Neck));
        Assert.Equal("shin.R", Name(names, bones, HumanoidBone.RightLowerLeg));
    }

    /// <summary>"None" leaves a part out, a node set by hand is not guessed again, and unknown nodes are ignored.</summary>
    [Fact]
    public void NoneAndUnknownOverrides()
    {
        var (names, parents) = Rigify(false);

        var bones = HumanoidMapper.Guess(names, parents,
        [
            Set(HumanoidBone.Neck, string.Empty), Set(HumanoidBone.LeftToes, "DEF-toe.R"),
            Set(HumanoidBone.Head, "gone"),
        ]);

        Assert.Null(Name(names, bones, HumanoidBone.Neck));
        Assert.Equal("DEF-toe.R", Name(names, bones, HumanoidBone.LeftToes));
        Assert.Null(Name(names, bones, HumanoidBone.RightToes));
        Assert.Equal("DEF-spine.006", Name(names, bones, HumanoidBone.Head));
        Assert.Empty(HumanoidMapper.Detect(names, parents, [Set(HumanoidBone.LeftHand, string.Empty)]));
    }

    /// <summary>An incomplete rig still says which required parts it lacks and maps the ones it has.</summary>
    [Fact]
    public void IncompleteGuessReportsMissingParts()
    {
        var (names, parents) = Tree("0:Hips 1:Spine 2:Head 1:LeftUpLeg 2:LeftLeg 3:LeftFoot");

        var bones = HumanoidMapper.Guess(names, parents, []);

        Assert.Equal("LeftFoot", Name(names, bones, HumanoidBone.LeftFoot));
        Assert.Contains(HumanoidBone.RightFoot, HumanoidMapper.Missing(bones));
        Assert.DoesNotContain(HumanoidBone.LeftFoot, HumanoidMapper.Missing(bones));
    }
}
