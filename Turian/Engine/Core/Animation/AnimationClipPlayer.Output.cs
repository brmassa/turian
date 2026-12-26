namespace Turian.Engine.Core;

public sealed partial class AnimationClipPlayer
{
    readonly AnimationEventMarker[] markers;
    readonly (Guid Id, AnimationEventAsset? Asset)[] events;

    // The node whose travel is root motion, or -1; and where it rests in the character's space.
    int root = -1;
    Transform rootRest;
    AnimationPose? probe;

    // Markers in time order with their events resolved, so raising them allocates nothing.
    static (AnimationEventMarker[], (Guid, AnimationEventAsset?)[]) Markers(AnimatorComponent owner,
        AnimationClipAsset clip, AnimationSetEntry? entry)
    {
        if (entry is null)
        {
            return ([], []);
        }

        AnimationEventMarker[] sorted =
        [
            .. entry.Events.Where(static marker => marker.Event is { IsEmpty: false })
                .Select(marker => new AnimationEventMarker
                {
                    Time = Math.Clamp(marker.Time, 0, Math.Max(clip.Duration, 0)),
                    Event = marker.Event,
                })
                .OrderBy(static marker => marker.Time),
        ];
        return (sorted,
            [.. sorted.Select(marker => (marker.Event!.AssetId, owner.LoadEvent(marker.Event.AssetId)))]);
    }

    internal void CollectEvents(AnimationStep step, Queue<AnimationEvent> into)
    {
        if (markers.Length == 0)
        {
            return;
        }

        Span<(float From, float To)> passes = stackalloc (float, float)[AnimationStep.MaxPasses];
        var count = step.Split(Clip.Duration, Loop, passes);
        var forward = step.Delta >= 0;
        for (var pass = 0; pass < count; pass++)
        {
            var (from, to) = passes[pass];
            var inclusive = pass > 0 || step.IncludesStart;
            for (var n = 0; n < markers.Length; n++)
            {
                var i = forward ? n : markers.Length - 1 - n;
                var at = markers[i].Time;
                if (Crosses(at, from, to, forward, inclusive))
                {
                    into.Enqueue(new AnimationEvent(owner, events[i].Id, events[i].Asset, Key, at));
                }
            }
        }
    }

    static bool Crosses(float at, float from, float to, bool forward, bool inclusive) => forward
        ? at <= to && (at > from || (inclusive && at >= from))
        : at >= to && (at < from || (inclusive && at <= from));

    // The travel and yaw over a step, in the space the character had when the step began.
    internal (Vector3 Position, float Yaw) RootMotion(AnimationStep step)
    {
        var position = Vector3.Zero;
        var yaw = 0f;
        if (!Prepare() || root < 0 || !(MathF.Abs(step.Delta) > 0))
        {
            return (position, yaw);
        }

        Span<(float From, float To)> passes = stackalloc (float, float)[AnimationStep.MaxPasses];
        var count = step.Split(Clip.Duration, Loop, passes);
        for (var pass = 0; pass < count; pass++)
        {
            var (fromOffset, fromYaw) = Motion(passes[pass].From);
            var (toOffset, toYaw) = Motion(passes[pass].To);
            var travel = Vector3.Transform(toOffset - fromOffset, Up(-fromYaw));
            position += Vector3.Transform(travel, Up(yaw));
            yaw += MathF.IEEERemainder(toYaw - fromYaw, MathF.Tau);
        }

        return (position, yaw);
    }

    static Quaternion Up(float yaw) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

    // Where the character must be, from its rest, for the stripped pose to look like the authored one.
    (Vector3 Offset, float Yaw) Motion(float at)
    {
        SampleRaw(at, probe!);
        var hips = Global(probe!, root);
        var yaw = Yaw(hips.Orientation);
        var offset = hips.Position - Vector3.Transform(rootRest.Position with { Y = 0 }, Up(yaw));
        offset.Y = owner.RootMotionVertical ? hips.Position.Y - rootRest.Position.Y : 0;
        return (offset, yaw);
    }

    // The turn about the up axis since rest (the twist part of the rotation).
    float Yaw(Quaternion orientation)
    {
        var turn = orientation * Quaternion.Inverse(rootRest.Orientation);
        return MathF.IEEERemainder(2 * MathF.Atan2(turn.Y, turn.W), MathF.Tau);
    }

    // Leaves the root over its rest place, facing its rest way.
    void Strip(AnimationPose pose)
    {
        if (root < 0 || !IsMoved(pose))
        {
            return;
        }

        var parent = target!.Parents[root];
        var above = parent < 0 ? Transform.Identity : Global(pose, parent);
        var hips = pose[root].AddParent(above);
        var position = hips.Position with { X = rootRest.Position.X, Z = rootRest.Position.Z };
        if (owner.RootMotionVertical)
        {
            position.Y = rootRest.Position.Y;
        }

        var stripped = hips with
        {
            Position = position,
            Orientation = Quaternion.Normalize(Up(-Yaw(hips.Orientation)) * hips.Orientation),
        };
        pose[root] = stripped.RemoveParent(above);
        pose.Driven[root] = true;
    }

    bool IsMoved(AnimationPose pose)
    {
        for (var node = root; node >= 0; node = target!.Parents[node])
        {
            if (pose.Driven[node])
            {
                return true;
            }
        }

        return false;
    }

    // The node's transform in the space of the animator's node, whatever lies between them.
    Transform Global(AnimationPose pose, int node)
    {
        var global = pose[node];
        for (var i = target!.Parents[node]; i >= 0; i = target.Parents[i])
        {
            global = global.AddParent(pose[i]);
        }

        return global;
    }

    // The hips of a humanoid, else the topmost node the clip moves.
    void PrepareRoot()
    {
        var count = target!.Names.Count;
        probe = new AnimationPose(count);
        root = target.IsHumanoid ? target.Humanoid[(int)HumanoidBone.Hips] : -1;
        if (root < 0)
        {
            var start = new AnimationPose(count);
            SampleRaw(0, start);
            SampleRaw(Clip.Duration / 2, probe);
            var end = new AnimationPose(count);
            SampleRaw(Clip.Duration, end);
            for (var i = 0; i < count && root < 0; i++)
            {
                if (start[i] != probe[i] || start[i] != end[i])
                {
                    root = i;
                }
            }
        }

        if (root >= 0)
        {
            probe.Reset(target);
            rootRest = Global(probe, root);
        }
    }
}
