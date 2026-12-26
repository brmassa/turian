namespace Turian.Engine.Core;

/// <summary>
/// Lets a chain or tree of nodes, such as hair, a tail or a cape, swing after the character's motion and spring back
/// to its animated shape. Every <see cref="SpringColliderComponent"/> below the same animator keeps it out.
/// </summary>
[ComponentContextMenu("Animation/Spring Bone")]
[TypeId("80422765-6bea-494e-abaa-276e706ba81c")]
[PublicAPI]
public class SpringBoneComponent : AnimationConstraintComponent
{
    // Longer steps would make a stiff chain explode; a very long frame just simulates less time.
    const float longestStep = 1f / 60;
    const int mostSteps = 4;

    readonly List<Joint> joints = [];
    readonly List<SpringColliderComponent> colliders = [];
    Node? bound;

    /// <summary>Gets or sets the first node that swings, with everything below it; this node when empty.</summary>
    public Node? Root { get; set; }

    /// <summary>Gets or sets how strongly the chain returns to its shape: the pull per metre, in m/s².</summary>
    public float Stiffness { get; set; } = 150;

    /// <summary>Gets or sets how fast the swinging dies out, per second.</summary>
    public float Damping { get; set; } = 8;

    /// <summary>Gets or sets a constant pull, in m/s². Hair modelled as it hangs already shows its weight.</summary>
    public Vector3 Gravity { get; set; }

    /// <summary>Gets or sets how thick the chain is for the colliders, in metres.</summary>
    public float Radius { get; set; } = 0.02f;

    /// <summary>
    /// Puts the chain at its animated shape with no swing. Call it after moving the character somewhere else, or after
    /// adding or removing nodes or colliders.
    /// </summary>
    public void Reset() => bound = null;

    /// <inheritdoc />
    protected override void Rest() => Reset();

    /// <inheritdoc />
    protected override void Solve(float deltaTime, float weight)
    {
        if ((Root ?? Node) is not { IsDestroyed: false } root)
        {
            return;
        }

        if (!ReferenceEquals(root, bound))
        {
            Bind(root);
        }

        var steps = Math.Clamp((int)MathF.Ceiling(deltaTime / longestStep), 1, mostSteps);
        var step = Math.Min(deltaTime / steps, longestStep);
        foreach (var joint in joints)
        {
            if (joint.Node.IsDestroyed)
            {
                Reset();
                return;
            }

            Swing(joint, steps, step, weight);
        }
    }

    void Swing(Joint joint, int steps, float step, float weight)
    {
        var place = joint.Node.GlobalTransform;
        var bone = Vector3.Transform(joint.Tail * place.Scale, place.Orientation);
        var length = bone.Length();
        if (!(length > 0))
        {
            return;
        }

        if (!joint.Started)
        {
            (joint.Started, joint.End) = (true, place.Position + bone);
        }

        for (var i = 0; i < steps && step > 0; i++)
        {
            Step(joint, place.Position, bone, length, step);
        }

        var turn = Arc(bone, joint.End - place.Position);
        Turn(joint.Node, Quaternion.Slerp(Quaternion.Identity, turn, weight));
    }

    void Step(Joint joint, Vector3 start, Vector3 bone, float length, float step)
    {
        var pull = Math.Min(Math.Max(Stiffness, 0) * step, 1 / step);
        joint.Velocity += ((start + bone - joint.End) * pull) + (Gravity * step);
        joint.Velocity *= MathF.Exp(-Math.Max(Damping, 0) * step);
        var end = Keep(joint.End + (joint.Velocity * step), start, bone, length);
        foreach (var collider in colliders)
        {
            if (!collider.IsDestroyed)
            {
                end = Keep(collider.PushOut(end, Radius), start, bone, length);
            }
        }

        joint.Velocity = (end - joint.End) / step;
        joint.End = end;
    }

    static Vector3 Keep(Vector3 end, Vector3 start, Vector3 bone, float length)
    {
        var line = end - start;
        return start + (line.Length() > 0 ? Vector3.Normalize(line) * length : bone);
    }

    void Bind(Node root)
    {
        bound = root;
        joints.Clear();
        AddJoints(root);
        colliders.Clear();
        AddColliders(Animator?.Node ?? root);
    }

    // Parents come first, so a joint starts from where the one above it left it.
    void AddJoints(Node node)
    {
        // The last node of a chain swings as if one more of its own length followed.
        var tail = node.Children.Count > 0
            ? node.Children[0].Position
            : Vector3.Transform(node.Position, Quaternion.Inverse(node.Orientation));
        joints.Add(new Joint(node, tail));
        foreach (var child in node.Children)
        {
            AddJoints(child);
        }
    }

    void AddColliders(Node node)
    {
        foreach (var component in node.Components)
        {
            if (component is SpringColliderComponent collider)
            {
                colliders.Add(collider);
            }
        }

        foreach (var child in node.Children)
        {
            AddColliders(child);
        }
    }

    sealed class Joint(Node node, Vector3 tail)
    {
        public readonly Node Node = node;
        public readonly Vector3 Tail = tail;
        public Vector3 End;
        public Vector3 Velocity;
        public bool Started;
    }
}
