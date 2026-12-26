namespace Turian.Engine.Core;

/// <summary>Bends an arm or a leg so that its end reaches a target, such as a hand on a handle.</summary>
[ComponentContextMenu("Animation/Two Bone IK")]
[TypeId("6b97b560-ce3a-440c-a4c0-5b8052e91e62")]
[PublicAPI]
public class TwoBoneIkComponent : AnimationConstraintComponent
{
    /// <summary>Gets or sets the end of the limb, a hand or a foot; its parent and grandparent bend.</summary>
    public Node? Tip { get; set; }

    /// <summary>Gets or sets what the end reaches for.</summary>
    public Node? Target { get; set; }

    /// <summary>Gets or sets what the elbow or knee points at; it keeps its animated side when empty.</summary>
    public Node? Pole { get; set; }

    /// <summary>Gets or sets how much the end also takes the target's orientation, from 0 to 1.</summary>
    [Range(0, 1)]
    public float RotationWeight { get; set; }

    Vector3? PolePosition => Pole is { IsDestroyed: false } pole ? pole.GlobalTransform.Position : null;

    /// <inheritdoc />
    protected override void Solve(float deltaTime, float weight)
    {
        if (Tip is not { IsDestroyed: false, Parent: { Parent: { } upper } lower } tip
            || Target is not { IsDestroyed: false } target)
        {
            return;
        }

        var goal = target.GlobalTransform;
        var end = tip.GlobalTransform;
        SolveLimb(upper, lower, tip, Vector3.Lerp(end.Position, goal.Position, weight), PolePosition, weight,
            Vector3.UnitZ);

        // The end keeps the way it was animated to face, whatever the limb did.
        var facing = Quaternion.Slerp(end.Orientation, goal.Orientation, weight * Math.Clamp(RotationWeight, 0, 1));
        Turn(tip, Quaternion.Normalize(facing * Quaternion.Inverse(tip.GlobalTransform.Orientation)));
    }
}
