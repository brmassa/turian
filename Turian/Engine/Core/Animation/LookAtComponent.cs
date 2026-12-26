namespace Turian.Engine.Core;

/// <summary>Turns a character's head, or any other node, towards a target.</summary>
[ComponentContextMenu("Animation/Look At")]
[TypeId("206296c7-cb50-4f2f-bf95-e402195bb972")]
[PublicAPI]
public class LookAtComponent : AnimationConstraintComponent
{
    SkeletonAsset? facingSkeleton;
    Vector3 facing = Vector3.UnitZ;

    // The turn on show, in the axes of the character, so that it settles and follows the character around.
    Quaternion turn = Quaternion.Identity;

    /// <summary>Gets or sets what to look at; without one the head settles back into its animation.</summary>
    public Node? Target { get; set; }

    /// <summary>Gets or sets the node to turn; the head of a humanoid when empty.</summary>
    public Node? Bone { get; set; }

    /// <summary>Gets or sets the way <see cref="Bone"/> looks, in its own axes; a humanoid's head knows its own.</summary>
    public Vector3 Axis { get; set; } = Vector3.UnitZ;

    /// <summary>Gets or sets the most degrees it turns away from its animated direction.</summary>
    [Range(0, 180)]
    public float MaxAngle { get; set; } = 70;

    /// <summary>Gets or sets the neck's share of a humanoid head's turn, from 0 to 1.</summary>
    [Range(0, 1)]
    public float NeckShare { get; set; } = 0.4f;

    /// <summary>Gets or sets about how many seconds the head takes to follow; zero follows at once.</summary>
    public float SettleSeconds { get; set; } = 0.15f;

    /// <inheritdoc />
    protected override void Solve(float deltaTime, float weight)
    {
        var animator = Animator;
        var bone = Bone ?? animator?.GetBone(HumanoidBone.Head);
        if (bone is { IsDestroyed: false })
        {
            Look(animator, bone, Settle(deltaTime, SettleSeconds), weight);
        }
    }

    void Look(AnimatorComponent? animator, Node bone, float settle, float weight)
    {
        var place = bone.GlobalTransform;
        var frame = (animator?.Node ?? bone.Parent ?? bone).GlobalTransform.Orientation;
        var from = Vector3.Transform(Bone is null ? Facing(animator!) : Axis, place.Orientation);
        var wanted = Quaternion.Inverse(frame) * Aim(from, place.Position) * frame;
        turn = Quaternion.Normalize(Quaternion.Slerp(turn, wanted, settle));
        var world = Quaternion.Slerp(Quaternion.Identity, frame * turn * Quaternion.Inverse(frame), weight);
        if (Bone is null)
        {
            world *= Quaternion.Inverse(TurnNeck(animator!, world));
        }

        Turn(bone, Quaternion.Normalize(world));
    }

    // Gives the neck its share of the head's turn, and returns it.
    Quaternion TurnNeck(AnimatorComponent animator, Quaternion world)
    {
        if (animator.GetBone(HumanoidBone.Neck) is not { IsDestroyed: false } neck)
        {
            return Quaternion.Identity;
        }

        var share = Quaternion.Slerp(Quaternion.Identity, world, Math.Clamp(NeckShare, 0, 1));
        Turn(neck, share);
        return share;
    }

    /// <inheritdoc />
    protected override void Rest() => turn = Quaternion.Identity;

    // The turn from a direction to the target, within the largest angle; none without a target.
    Quaternion Aim(Vector3 from, Vector3 place)
    {
        if (Target is not { IsDestroyed: false } target)
        {
            return Quaternion.Identity;
        }

        var arc = Arc(from, target.GlobalTransform.Position - place);
        var angle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(arc.W), 0, 1));
        var most = Math.Clamp(MaxAngle, 0, 180) * (MathF.PI / 180);
        return angle > most ? Quaternion.Slerp(Quaternion.Identity, arc, most / angle) : arc;
    }

    // The way the body faces at rest, in the head's axes, which every rig orients differently.
    Vector3 Facing(AnimatorComponent animator)
    {
        if (animator.TargetSkeleton is { } skeleton && !ReferenceEquals(skeleton, facingSkeleton))
        {
            facingSkeleton = skeleton;
            var rest = AnimationRetargeter.Globals(skeleton.Parents, skeleton.Rest);
            var body = AnimationRetargeter.BodyFrame(skeleton, rest) ?? Quaternion.Identity;
            facing = Vector3.Transform(Vector3.Transform(Vector3.UnitZ, body),
                Quaternion.Inverse(rest[skeleton.Humanoid[(int)HumanoidBone.Head]].Orientation));
        }

        return facing;
    }
}
