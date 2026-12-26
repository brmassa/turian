using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks body part detection on the node names of real rigs.</summary>
public class HumanoidMapperTests
{
    const string mixamo = "0:Lola 0:mixamorig:Hips 1:mixamorig:Spine 2:mixamorig:Spine1 3:mixamorig:Spine2 4:mixamorig:Neck "
        + "5:mixamorig:Head 6:mixamorig:HeadTop_End 6:mixamorig:LeftEye 6:mixamorig:RightEye "
        + "4:mixamorig:LeftShoulder 5:mixamorig:LeftArm 6:mixamorig:LeftForeArm 7:mixamorig:LeftHand "
        + "8:mixamorig:LeftHandThumb1 9:mixamorig:LeftHandThumb2 10:mixamorig:LeftHandThumb3 "
        + "11:mixamorig:LeftHandThumb4 8:mixamorig:LeftHandIndex1 9:mixamorig:LeftHandIndex2 "
        + "10:mixamorig:LeftHandIndex3 11:mixamorig:LeftHandIndex4 8:mixamorig:LeftHandMiddle1 "
        + "9:mixamorig:LeftHandMiddle2 10:mixamorig:LeftHandMiddle3 11:mixamorig:LeftHandMiddle4 "
        + "8:mixamorig:LeftHandRing1 9:mixamorig:LeftHandRing2 10:mixamorig:LeftHandRing3 "
        + "11:mixamorig:LeftHandRing4 8:mixamorig:LeftHandPinky1 9:mixamorig:LeftHandPinky2 "
        + "10:mixamorig:LeftHandPinky3 11:mixamorig:LeftHandPinky4 4:mixamorig:RightShoulder "
        + "5:mixamorig:RightArm 6:mixamorig:RightForeArm 7:mixamorig:RightHand 8:mixamorig:RightHandThumb1 "
        + "9:mixamorig:RightHandThumb2 10:mixamorig:RightHandThumb3 11:mixamorig:RightHandThumb4 "
        + "8:mixamorig:RightHandIndex1 9:mixamorig:RightHandIndex2 10:mixamorig:RightHandIndex3 "
        + "11:mixamorig:RightHandIndex4 8:mixamorig:RightHandMiddle1 9:mixamorig:RightHandMiddle2 "
        + "10:mixamorig:RightHandMiddle3 11:mixamorig:RightHandMiddle4 8:mixamorig:RightHandRing1 "
        + "9:mixamorig:RightHandRing2 10:mixamorig:RightHandRing3 11:mixamorig:RightHandRing4 "
        + "8:mixamorig:RightHandPinky1 9:mixamorig:RightHandPinky2 10:mixamorig:RightHandPinky3 "
        + "11:mixamorig:RightHandPinky4 1:mixamorig:LeftUpLeg 2:mixamorig:LeftLeg 3:mixamorig:LeftFoot "
        + "4:mixamorig:LeftToeBase 5:mixamorig:LeftToe_End 1:mixamorig:RightUpLeg 2:mixamorig:RightLeg "
        + "3:mixamorig:RightFoot 4:mixamorig:RightToeBase 5:mixamorig:RightToe_End";

    const string unreal = "0:Armature 1:root 2:pelvis 3:spine_01 4:spine_02 5:spine_03 6:neck_01 7:Head 6:clavicle_l "
        + "7:upperarm_l 8:lowerarm_l 9:hand_l 10:index_01_l 11:index_02_l 12:index_03_l 13:index_04_leaf_l "
        + "10:middle_01_l 11:middle_02_l 12:middle_03_l 13:middle_04_leaf_l 10:pinky_01_l 11:pinky_02_l "
        + "12:pinky_03_l 13:pinky_04_leaf_l 10:ring_01_l 11:ring_02_l 12:ring_03_l 13:ring_04_leaf_l "
        + "10:thumb_01_l 11:thumb_02_l 12:thumb_03_l 13:thumb_04_leaf_l 6:clavicle_r 7:upperarm_r "
        + "8:lowerarm_r 9:hand_r 10:index_01_r 11:index_02_r 12:index_03_r 13:index_04_leaf_r 10:middle_01_r "
        + "11:middle_02_r 12:middle_03_r 13:middle_04_leaf_r 10:pinky_01_r 11:pinky_02_r 12:pinky_03_r "
        + "13:pinky_04_leaf_r 10:ring_01_r 11:ring_02_r 12:ring_03_r 13:ring_04_leaf_r 10:thumb_01_r "
        + "11:thumb_02_r 12:thumb_03_r 13:thumb_04_leaf_r 3:thigh_l 4:calf_l 5:foot_l 6:ball_l 7:ball_leaf_l "
        + "3:thigh_r 4:calf_r 5:foot_r 6:ball_r 7:ball_leaf_r";

    const string imp = "0:Armature 1:root 2:pelvis 3:spine_01 4:spine_02 5:spine_03 6:neck_01 7:Head 6:clavicle_l "
        + "7:upperarm_l 8:lowerarm_l 9:hand_l 10:index_01_l 11:index_02_l 12:index_03_l 13:index_04_leaf_l "
        + "10:middle_01_l 11:middle_02_l 12:middle_03_l 13:middle_04_leaf_l 10:ring_01_l 11:ring_02_l "
        + "12:ring_03_l 13:ring_04_leaf_l 10:thumb_01_l 11:thumb_02_l 12:thumb_03_l 13:thumb_04_leaf_l "
        + "6:clavicle_r 7:upperarm_r 8:lowerarm_r 9:hand_r 10:index_01_r 11:index_02_r 12:index_03_r "
        + "13:index_04_leaf_r 10:middle_01_r 11:middle_02_r 12:middle_03_r 13:middle_04_leaf_r 10:ring_01_r "
        + "11:ring_02_r 12:ring_03_r 13:ring_04_leaf_r 10:thumb_01_r 11:thumb_02_r 12:thumb_03_r "
        + "13:thumb_04_leaf_r 3:thigh_l 4:calf_l 5:foot_l 6:ball_l 3:thigh_r 4:calf_r 5:foot_r 6:ball_r";

    const string kenney = "0:Root 1:characterMedium 1:HipsCtrl 2:Hips 3:LeftUpLeg 4:LeftLeg 5:LeftFoot 6:LeftToes "
        + "7:LeftToes_end 3:RightUpLeg 4:RightLeg 5:RightFoot 6:RightToes 7:RightToes_end 3:Spine 4:Chest "
        + "5:UpperChest 6:LeftShoulder 7:LeftArm 8:LeftForeArm 9:LeftHand 10:LeftHandIndex1 "
        + "11:LeftHandIndex2 12:LeftHandIndex3 13:LeftHandIndex3_end 10:LeftHandThumb1 11:LeftHandThumb2 "
        + "12:LeftHandThumb2_end 6:RightShoulder 7:RightArm 8:RightForeArm 9:RightHand 10:RightHandIndex1 "
        + "11:RightHandIndex2 12:RightHandIndex3 13:RightHandIndex3_end 10:RightHandThumb1 "
        + "11:RightHandThumb2 12:RightHandThumb2_end 6:Neck 7:Head 8:Head_end 1:LeftFootCtrl "
        + "2:LeftFootRollCtrl 2:LeftHeelRoll 3:LeftToeRoll 4:LeftFootIK 5:LeftFootIK_end 2:LeftKneeCtrl "
        + "1:RightFootCtrl 2:RightFootRollCtrl 2:RightHeelRoll 3:RightToeRoll 4:RightFootIK "
        + "5:RightFootIK_end 2:RightKneeCtrl";

    const string blender = "0:Armature 1:Hips 2:Abdomen 3:Torso 4:Neck 5:Head 4:Shoulder.L 5:UpperArm.L 6:LowerArm.L 7:Palm.L "
        + "8:Thumb1.L 9:Thumb2.L 10:Thumb3.L 8:Index1.L 9:Index2.L 10:Index3.L 4:Shoulder.R 5:UpperArm.R "
        + "6:LowerArm.R 7:Palm.R 8:Thumb1.R 9:Thumb2.R 10:Thumb3.R 8:Index1.R 9:Index2.R 10:Index3.R "
        + "2:UpperLeg.L 3:LowerLeg.L 4:Foot.L 2:UpperLeg.R 3:LowerLeg.R 4:Foot.R "
        + "1:PoleTarget.L 1:PoleTarget.R";

    const string vrm = "0:Root 1:J_Bip_C_Hips 2:J_Bip_C_Spine 3:J_Bip_C_Chest 4:J_Bip_C_UpperChest 5:J_Bip_C_Neck "
        + "6:J_Bip_C_Head 5:J_Bip_L_Shoulder 6:J_Bip_L_UpperArm 7:J_Bip_L_LowerArm 8:J_Bip_L_Hand "
        + "9:J_Bip_L_Little1 10:J_Bip_L_Little2 11:J_Bip_L_Little3 5:J_Bip_R_Shoulder 6:J_Bip_R_UpperArm "
        + "7:J_Bip_R_LowerArm 8:J_Bip_R_Hand 9:J_Bip_R_Little1 10:J_Bip_R_Little2 11:J_Bip_R_Little3 "
        + "2:J_Bip_L_UpperLeg 3:J_Bip_L_LowerLeg 4:J_Bip_L_Foot 5:J_Bip_L_ToeBase 2:J_Bip_R_UpperLeg "
        + "3:J_Bip_R_LowerLeg 4:J_Bip_R_Foot 5:J_Bip_R_ToeBase";

    const string unity = "0:Hips 1:Spine 2:Head 2:LeftUpperArm 3:LeftLowerArm 4:LeftHand 5:LeftThumbProximal "
        + "6:LeftThumbIntermediate 7:LeftThumbDistal 5:LeftLittleProximal 6:LeftLittleIntermediate "
        + "7:LeftLittleDistal 2:RightUpperArm 3:RightLowerArm 4:RightHand 5:RightThumbProximal "
        + "6:RightThumbIntermediate 7:RightThumbDistal 5:RightLittleProximal 6:RightLittleIntermediate "
        + "7:RightLittleDistal 1:LeftUpperLeg 2:LeftLowerLeg 3:LeftFoot 4:LeftToes 1:RightUpperLeg "
        + "2:RightLowerLeg 3:RightFoot 4:RightToes";

    static string? Mapped(string rig, HumanoidBone bone)
    {
        var (names, parents) = Tree(rig);
        var bones = HumanoidMapper.Detect(names, parents);
        Assert.NotEmpty(bones);
        var node = bones[(int)bone];
        return node < 0 ? null : names[node];
    }

    static void Check(string rig, params (HumanoidBone Bone, string? Name)[] expected)
    {
        foreach (var (bone, name) in expected)
        {
            Assert.Equal((bone, name), (bone, Mapped(rig, bone)));
        }
    }

    /// <summary>Mixamo names, with their namespace and three spine bones.</summary>
    [Fact]
    public void Mixamo() => Check(mixamo,
        (HumanoidBone.Hips, "mixamorig:Hips"), (HumanoidBone.Spine, "mixamorig:Spine"),
        (HumanoidBone.Chest, "mixamorig:Spine1"), (HumanoidBone.UpperChest, "mixamorig:Spine2"),
        (HumanoidBone.Head, "mixamorig:Head"), (HumanoidBone.LeftUpperArm, "mixamorig:LeftArm"),
        (HumanoidBone.RightLowerLeg, "mixamorig:RightLeg"), (HumanoidBone.LeftToes, "mixamorig:LeftToeBase"),
        (HumanoidBone.LeftIndex1, "mixamorig:LeftHandIndex1"),
        (HumanoidBone.RightLittle3, "mixamorig:RightHandPinky3"));

    /// <summary>The Unreal mannequin names used by the Quaternius GLB files, with and without little fingers.</summary>
    [Fact]
    public void UnrealMannequin()
    {
        Check(unreal,
            (HumanoidBone.Hips, "pelvis"), (HumanoidBone.Spine, "spine_01"), (HumanoidBone.UpperChest, "spine_03"),
            (HumanoidBone.Neck, "neck_01"), (HumanoidBone.LeftShoulder, "clavicle_l"),
            (HumanoidBone.RightHand, "hand_r"), (HumanoidBone.LeftThumb3, "thumb_03_l"),
            (HumanoidBone.RightLittle1, "pinky_01_r"), (HumanoidBone.LeftUpperLeg, "thigh_l"),
            (HumanoidBone.RightToes, "ball_r"));
        Check(imp, (HumanoidBone.LeftRing2, "ring_02_l"), (HumanoidBone.LeftLittle1, null));
    }

    /// <summary>Kenney's rig, whose control and end bones must stay unmapped.</summary>
    [Fact]
    public void Kenney() => Check(kenney,
        (HumanoidBone.Hips, "Hips"), (HumanoidBone.Chest, "Chest"), (HumanoidBone.UpperChest, "UpperChest"),
        (HumanoidBone.LeftLowerArm, "LeftForeArm"), (HumanoidBone.LeftThumb2, "LeftHandThumb2"),
        (HumanoidBone.LeftThumb3, null), (HumanoidBone.LeftFoot, "LeftFoot"), (HumanoidBone.RightToes, "RightToes"),
        (HumanoidBone.Head, "Head"));

    /// <summary>Blender style names with dotted side markers.</summary>
    [Fact]
    public void Blender() => Check(blender,
        (HumanoidBone.Spine, "Abdomen"),
        (HumanoidBone.Chest, "Torso"), (HumanoidBone.UpperChest, null), (HumanoidBone.LeftHand, "Palm.L"),
        (HumanoidBone.RightUpperArm, "UpperArm.R"), (HumanoidBone.LeftLowerLeg, "LowerLeg.L"),
        (HumanoidBone.RightIndex2, "Index2.R"));

    /// <summary>The number of a 3ds Max biped's prefix is not part of the bone's name.</summary>
    [Fact]
    public void NumberedBiped() => Check(
        vrm.Replace("J_Bip_C_", "Bip01_", StringComparison.Ordinal)
            .Replace("J_Bip_", "Bip01_", StringComparison.Ordinal),
        (HumanoidBone.Hips, "Bip01_Hips"), (HumanoidBone.LeftUpperArm, "Bip01_L_UpperArm"));

    /// <summary>VRM's exported names and Unity's humanoid names.</summary>
    [Fact]
    public void VrmAndUnity()
    {
        Check(vrm, (HumanoidBone.Hips, "J_Bip_C_Hips"), (HumanoidBone.LeftUpperArm, "J_Bip_L_UpperArm"),
            (HumanoidBone.RightLittle2, "J_Bip_R_Little2"));
        Check(unity, (HumanoidBone.LeftThumb1, "LeftThumbProximal"), (HumanoidBone.RightThumb3, "RightThumbDistal"),
            (HumanoidBone.LeftLittle2, "LeftLittleIntermediate"), (HumanoidBone.Neck, null));
    }

    /// <summary>A rig lacking a required part is not a humanoid.</summary>
    [Fact]
    public void PartialRigsAreNotHumanoid()
    {
        var (names, parents) = Tree("0:Hips 1:Spine 2:Head 1:LeftUpLeg 2:LeftLeg 3:LeftFoot");

        Assert.Empty(HumanoidMapper.Detect(names, parents));
    }
}
