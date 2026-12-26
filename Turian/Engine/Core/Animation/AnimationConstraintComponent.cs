namespace Turian.Engine.Core;

/// <summary>
/// Adjusts a character's nodes after its animation is applied. Constraints run in hierarchy order, and in component
/// order on one node; each sees what the earlier ones did.
/// </summary>
[PublicAPI]
public abstract partial class AnimationConstraintComponent : Component
{
    readonly List<(Node Node, Transform Before, Transform After)> written = [];

    /// <summary>Gets or sets how much of the adjustment shows, from 0 to 1.</summary>
    [Range(0, 1)]
    public float Weight { get; set; } = 1;

    /// <summary>Gets the animator on this node or the nearest one above it.</summary>
    protected AnimatorComponent? Animator
    {
        get
        {
            for (var node = Node; node is not null; node = node.Parent)
            {
                if (node.GetComponent<AnimatorComponent>() is { } animator)
                {
                    return animator;
                }
            }

            return null;
        }
    }

    /// <summary>Adjusts the nodes, through <see cref="Write"/>, <see cref="Turn"/> and <see cref="Move"/> only.</summary>
    /// <param name="deltaTime">Seconds of game time since the last frame.</param>
    /// <param name="weight"><see cref="Weight"/>, clamped and above zero.</param>
    protected abstract void Solve(float deltaTime, float weight);

    /// <summary>Called instead of <see cref="Solve"/> while <see cref="Weight"/> is zero.</summary>
    protected virtual void Rest()
    {
    }

    /// <summary>Sets a node's local transform until the next frame's animation.</summary>
    /// <param name="node">The node.</param>
    /// <param name="transform">Its new local transform.</param>
    protected void Write(Node node, Transform transform)
    {
        ArgumentNullException.ThrowIfNull(node);
        var before = node.Transform;
        node.Transform = transform;
        written.Add((node, before, transform));
    }

    /// <summary>Turns a node about its own place.</summary>
    /// <param name="node">The node.</param>
    /// <param name="turn">The turn, in world axes.</param>
    protected void Turn(Node node, Quaternion turn)
    {
        ArgumentNullException.ThrowIfNull(node);
        var orientation = turn * node.GlobalTransform.Orientation;
        var above = node.Parent?.GlobalTransform.Orientation ?? Quaternion.Identity;
        Write(node, node.Transform with
        {
            Orientation = Quaternion.Normalize(Quaternion.Inverse(above) * orientation),
        });
    }

    /// <summary>Moves a node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="travel">The travel, in world space.</param>
    protected void Move(Node node, Vector3 travel)
    {
        ArgumentNullException.ThrowIfNull(node);
        var place = Transform.Identity with { Position = node.GlobalTransform.Position + travel };
        Write(node, node.Transform with
        {
            Position = node.Parent is { } parent ? place.RemoveParent(parent.GlobalTransform).Position : place.Position,
        });
    }

    /// <summary>Gets the shortest turn from one direction to another; none when either has no length.</summary>
    /// <param name="from">The direction to turn.</param>
    /// <param name="to">The direction it takes.</param>
    protected static Quaternion Arc(Vector3 from, Vector3 to) => AnimationRetargeter.Arc(from, to);

    /// <summary>Gets the share of the way a value settles in a frame, the same at any frame rate.</summary>
    /// <param name="deltaTime">Seconds since the last frame.</param>
    /// <param name="seconds">The time constant; zero arrives at once.</param>
    protected static float Settle(float deltaTime, float seconds) =>
        seconds > 0 ? 1 - MathF.Exp(-deltaTime / seconds) : 1;

    internal void Evaluate(float deltaTime)
    {
        var weight = Math.Clamp(Weight, 0, 1);
        if (weight > 0)
        {
            Solve(deltaTime, weight);
        }
        else
        {
            Rest();
        }
    }

    // The animation writes only the nodes it drives, so an adjustment left on another node would add up over frames.
    // A node something else has moved since is left alone.
    internal void Restore()
    {
        for (var i = written.Count - 1; i >= 0; i--)
        {
            var (node, before, after) = written[i];
            if (!node.IsDestroyed && node.Transform == after)
            {
                node.Transform = before;
            }
        }

        written.Clear();
    }
}
