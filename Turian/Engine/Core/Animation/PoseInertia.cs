namespace Turian.Engine.Core;

/// <summary>
/// Carries a pose into another one: remembers how far, and how fast, the pose on show was from the new one, and adds
/// that distance to the new one while it decays. The old animation is not needed any more.
/// </summary>
/// <param name="count">The number of nodes.</param>
/// <param name="morphs">The number of morph weights.</param>
sealed class PoseInertia(int count, int morphs)
{
    readonly (Vector3 Axis, InertialDecay Decay)[] positions = new (Vector3, InertialDecay)[count];
    readonly (Vector3 Axis, InertialDecay Decay)[] orientations = new (Vector3, InertialDecay)[count];
    readonly (Vector3 Axis, InertialDecay Decay)[] scales = new (Vector3, InertialDecay)[count];
    readonly InertialDecay[] morphWeights = new InertialDecay[morphs];
    readonly bool[] driven = new bool[count];
    readonly bool[] morphDriven = new bool[morphs];

    /// <summary>Measures the distance to a new pose.</summary>
    /// <param name="shown">The pose on show.</param>
    /// <param name="before">The pose on show one frame earlier.</param>
    /// <param name="frameSeconds">The time between those two; zero when they are not one motion.</param>
    /// <param name="target">The first pose of the new animation.</param>
    /// <param name="duration">How long the distance may take to vanish, in seconds.</param>
    public void Begin(AnimationPose shown, AnimationPose before, float frameSeconds, AnimationPose target,
        float duration)
    {
        var rate = frameSeconds > 0 ? 1 / frameSeconds : 0;
        for (var i = 0; i < count; i++)
        {
            driven[i] = shown.Driven[i];
            positions[i] = Along(shown.Positions[i] - target.Positions[i], before.Positions[i] - target.Positions[i],
                rate, duration);
            scales[i] = Along(shown.Scales[i] - target.Scales[i], before.Scales[i] - target.Scales[i], rate, duration);
            orientations[i] = Around(shown.Orientations[i], before.Orientations[i], target.Orientations[i], rate,
                duration);
        }

        for (var i = 0; i < morphs; i++)
        {
            morphDriven[i] = shown.MorphDriven[i];
            morphWeights[i] = new(shown.MorphWeights[i] - target.MorphWeights[i],
                (shown.MorphWeights[i] - before.MorphWeights[i]) * rate, duration);
        }
    }

    /// <summary>Adds what is left of the distance.</summary>
    /// <param name="pose">This frame's pose of the new animation.</param>
    /// <param name="elapsed">Seconds since the change.</param>
    public void Apply(AnimationPose pose, float elapsed)
    {
        for (var i = 0; i < count; i++)
        {
            pose.Positions[i] += positions[i].Axis * positions[i].Decay.At(elapsed);
            pose.Scales[i] += scales[i].Axis * scales[i].Decay.At(elapsed);
            pose.Orientations[i] = Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(orientations[i].Axis, orientations[i].Decay.At(elapsed))
                * pose.Orientations[i]);
            pose.Driven[i] |= driven[i];
        }

        for (var i = 0; i < morphs; i++)
        {
            pose.MorphWeights[i] += morphWeights[i].At(elapsed);
            pose.MorphDriven[i] |= morphDriven[i];
        }
    }

    // The speed is taken along the distance only; the rest of it would bend the path away from the new pose.
    static (Vector3, InertialDecay) Along(Vector3 offset, Vector3 before, float rate, float duration)
    {
        var length = offset.Length();
        if (!(length > 0))
        {
            return default;
        }

        var axis = offset / length;
        return (axis, new(length, (length - Vector3.Dot(before, axis)) * rate, duration));
    }

    static (Vector3, InertialDecay) Around(Quaternion shown, Quaternion before, Quaternion target, float rate,
        float duration)
    {
        var inverse = Quaternion.Inverse(target);
        var offset = Quaternion.Normalize(shown * inverse);
        offset = offset.W < 0 ? -offset : offset;
        var sine = new Vector3(offset.X, offset.Y, offset.Z);
        var length = sine.Length();
        if (!(length > 0))
        {
            return (Vector3.UnitX, default);
        }

        var axis = sine / length;
        var angle = 2 * MathF.Atan2(length, offset.W);
        var earlier = before * inverse;
        var angleBefore = 2 * MathF.Atan2(Vector3.Dot(new(earlier.X, earlier.Y, earlier.Z), axis), earlier.W);
        return (axis, new(angle, MathF.IEEERemainder(angle - angleBefore, MathF.Tau) * rate, duration));
    }
}
