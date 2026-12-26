namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    readonly Queue<AnimationEvent> raised = new();
    Vector3 motion;
    float turn;

    // The root motion on show, per second, and as it was when the cross-fade began.
    (Vector3 Travel, float Turn) speed;
    (Vector3 Travel, float Turn) frozenSpeed;

    /// <summary>Raised after the pose is written, once for each marker of the playing clip that was crossed.</summary>
    public event Action<AnimationEvent>? EventRaised;

    /// <summary>Gets the last <see cref="Advance"/>'s root motion, when <see cref="RootMotionMode"/> takes it.</summary>
    [JsonIgnore, Hide]
    public RootMotionDelta RootMotionDelta { get; private set; } = new(Vector3.Zero, Quaternion.Identity);

    /// <summary>Queues the events of a step, for an <see cref="Evaluate"/> override.</summary>
    /// <param name="player">The player that stepped.</param>
    /// <param name="step">The stretch of the clip it travelled.</param>
    protected void RaiseEvents(AnimationClipPlayer player, AnimationStep step)
    {
        ArgumentNullException.ThrowIfNull(player);
        player.CollectEvents(step, raised);
    }

    /// <summary>Adds a step's share of root motion to this frame's, for an <see cref="Evaluate"/> override.</summary>
    /// <param name="player">The player that stepped.</param>
    /// <param name="step">The stretch of the clip it travelled.</param>
    /// <param name="weight">The clip's share of the blend.</param>
    protected void AddRootMotion(AnimationClipPlayer player, AnimationStep step, float weight = 1)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (RootMotionMode == RootMotionMode.None)
        {
            return;
        }

        var (position, yaw) = player.RootMotion(step);
        motion += position * weight;
        turn += yaw * weight;
    }

    void BeginRootMotion()
    {
        motion = Vector3.Zero;
        turn = 0;
        RootMotionDelta = new(Vector3.Zero, Quaternion.Identity);
    }

    void FreezeRootMotion() => frozenSpeed = speed;

    void AddFrozenRootMotion(float deltaTime, float weight)
    {
        if (RootMotionMode != RootMotionMode.None)
        {
            motion += frozenSpeed.Travel * (deltaTime * weight);
            turn += frozenSpeed.Turn * (deltaTime * weight);
        }
    }

    void EndRootMotion(float deltaTime)
    {
        if (deltaTime > 0)
        {
            speed = (motion / deltaTime, turn / deltaTime);
        }

        RootMotionDelta = new(motion, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn));
        if (RootMotionMode != RootMotionMode.Apply || Node is not { } node)
        {
            return;
        }

        var transform = node.Transform;
        node.Transform = transform with
        {
            Position = transform.Position + Vector3.Transform(motion * transform.Scale, transform.Orientation),
            Orientation = Quaternion.Normalize(transform.Orientation * RootMotionDelta.Rotation),
        };
    }

    // A listener may play, stop, advance or destroy, so each event leaves the queue before anyone sees it.
    void Deliver()
    {
        while (raised.TryDequeue(out var e))
        {
            EventRaised?.Invoke(e);
            NotifyListeners(in e);
            if (IsDestroyed || Node is null or { IsDestroyed: true })
            {
                raised.Clear();
            }
        }
    }

    void NotifyListeners(in AnimationEvent e)
    {
        var node = Node;
        for (var i = 0; node is not null && i < node.Components.Count; i++)
        {
            if (node.Components[i] is IAnimationEventListener listener && node.Components[i].IsActive)
            {
                listener.OnAnimationEvent(in e);
            }
        }
    }
}
