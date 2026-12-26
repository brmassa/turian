using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks body parts set by hand, incomplete guesses and Rigify names.</summary>
public class HumanoidBoneMapTests
{
    // Legs hang under the hips, or beside them as some exports have it.
    static string Rigify(bool beside)
    {
        var depth = beside ? 1 : 2;
        var leg = $"{depth}:DEF-thigh.L {depth + 1}:DEF-shin.L {depth + 2}:DEF-foot.L {depth + 3}:DEF-toe.L";
        return "0:rig 1:DEF-spine 2:DEF-spine.001 3:DEF-spine.002 4:DEF-spine.003 "
            + "5:DEF-shoulder.L 6:DEF-upper_arm.L 7:DEF-forearm.L 8:DEF-hand.L 9:DEF-f_index.01.L "
            + "5:DEF-shoulder.R 6:DEF-upper_arm.R 7:DEF-forearm.R 8:DEF-hand.R "
            + "5:DEF-spine.004 6:DEF-spine.005 7:DEF-spine.006 "
            + $"{leg} {leg.Replace(".L", ".R", StringComparison.Ordinal)}";
    }

    static HumanoidBoneOverride Set(HumanoidBone bone, string node) => new() { Bone = bone, Node = node };

    static string? Name(string[] names, IReadOnlyList<int> bones, HumanoidBone bone) =>
        bones[(int)bone] < 0 ? null : names[bones[(int)bone]];

    /// <summary>A plain Rigify deform rig is a humanoid with no help.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RigifyIsDetected(bool beside)
    {
        var (names, parents) = Tree(Rigify(beside));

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
        var (names, parents) = Tree(Rigify(false).Replace("DEF-", "", StringComparison.Ordinal));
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
        var (names, parents) = Tree(Rigify(false));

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
