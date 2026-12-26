namespace Turian.Engine.Core;

/// <summary>
/// Puts a humanoid's feet on the ground physics finds under them, for clips authored on a flat floor: each foot is
/// raised or lowered by as much as the ground under it differs from the character's own height.
/// </summary>
/// <remarks>Set <see cref="AnimationConstraintComponent.Weight"/> to zero while the character is in the air.</remarks>
[ComponentContextMenu("Animation/Foot Placement")]
[TypeId("e0ec87b6-ed69-4ba3-9998-72d8d577baff")]
[PublicAPI]
public partial class FootPlacementComponent : AnimationConstraintComponent
{
    // The cosine of the steepest ground a sole lies on, 60 degrees; it stays level on anything steeper.
    const float steepest = 0.5f;

    readonly Foot[] feet =
    [
        new(HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot),
        new(HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot),
    ];

    /// <summary>The physics queries that find the ground, or <c>null</c> in a host without them.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public IPhysicsQueries? Physics { get; private set; }

    /// <summary>
    /// Gets or sets the physics layers that are ground. Colliders below the animator are never ground; leave out the
    /// layer of a collider above it.
    /// </summary>
    public LayerMask Ground { get; set; } = LayerMask.Everything;

    /// <summary>Gets or sets how far above and below the character's height ground is looked for, in metres.</summary>
    public float StepHeight { get; set; } = 0.5f;

    /// <summary>Gets or sets whether the soles take the slope of the ground.</summary>
    public bool AlignToSlope { get; set; } = true;

    /// <summary>Gets or sets about how many seconds the feet take to follow the ground; zero follows at once.</summary>
    public float SettleSeconds { get; set; } = 0.08f;

    /// <inheritdoc />
    protected override void Solve(float deltaTime, float weight)
    {
        if (Animator is not { Node: { } body } animator || Physics is not { } physics
            || animator.GetBone(HumanoidBone.Hips) is not { IsDestroyed: false } hips)
        {
            return;
        }

        Stand(animator, body, hips, physics, Settle(deltaTime, SettleSeconds), weight);
    }

    void Stand(AnimatorComponent animator, Node body, Node hips, IPhysicsQueries physics, float settle, float weight)
    {
        var frame = body.GlobalTransform;
        var up = Vector3.Transform(Vector3.UnitY, frame.Orientation);
        var forward = Vector3.Transform(Vector3.UnitZ, frame.Orientation);
        var lowest = float.MaxValue;
        foreach (var foot in feet)
        {
            if (!foot.Find(animator))
            {
                return;
            }

            var pose = foot.End!.GlobalTransform;
            foot.Follow(pose, Probe(physics, body, pose.Position, frame.Position, up), settle);
            lowest = Math.Min(lowest, foot.Height);
        }

        // The hips follow the lower foot, or its leg would have to be longer than it is.
        Move(hips, up * (lowest * weight));
        foreach (var foot in feet)
        {
            Place(foot, up, forward, weight);
        }
    }

    void Place(Foot foot, Vector3 up, Vector3 forward, float weight)
    {
        SolveLimb(foot.Upper!, foot.Lower!, foot.End!, foot.Pose.Position + (up * (foot.Height * weight)), null, 0,
            forward);
        var slope = Quaternion.Slerp(Quaternion.Identity, Arc(up, foot.Normal), weight);
        Turn(foot.End!, Quaternion.Normalize(slope * foot.Pose.Orientation
            * Quaternion.Inverse(foot.End!.GlobalTransform.Orientation)));
    }

    /// <inheritdoc />
    protected override void Rest()
    {
        foreach (var foot in feet)
        {
            (foot.Height, foot.Normal) = (0, Vector3.UnitY);
        }
    }

    (float Height, Vector3 Normal) Probe(IPhysicsQueries physics, Node body, Vector3 foot, Vector3 floor, Vector3 up)
    {
        var rise = Vector3.Dot(foot - floor, up);
        var hits = physics.RaycastAll(new Ray(foot + (up * (StepHeight - rise)), -up), StepHeight * 2, Ground);
        for (var i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            if (hit.IsTrigger || IsWithin(hit.Node, body))
            {
                continue;
            }

            var height = StepHeight - hit.Distance;
            var level = Vector3.Dot(hit.Normal, up);
            // A turned sole needs its ankle higher to stay as far from the ground.
            return AlignToSlope && level > steepest ? (height + (rise * ((1 / level) - 1)), hit.Normal) : (height, up);
        }

        return (0, up);
    }

    static bool IsWithin(Node? node, Node ancestor)
    {
        for (; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    sealed class Foot(HumanoidBone upper, HumanoidBone lower, HumanoidBone end)
    {
        public Node? Upper;
        public Node? Lower;
        public Node? End;
        public Transform Pose;
        public float Height;
        public Vector3 Normal = Vector3.UnitY;

        public void Follow(Transform pose, (float Height, Vector3 Normal) ground, float settle)
        {
            Pose = pose;
            Height += (ground.Height - Height) * settle;
            Normal = Vector3.Normalize(Vector3.Lerp(Normal, ground.Normal, settle));
        }

        public bool Find(AnimatorComponent animator)
        {
            (Upper, Lower, End) = (animator.GetBone(upper), animator.GetBone(lower), animator.GetBone(end));
            return Upper is { IsDestroyed: false } && Lower is { IsDestroyed: false } && End is { IsDestroyed: false };
        }
    }
}
