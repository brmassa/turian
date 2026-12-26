namespace Turian.Engine.Core;

public sealed partial class AnimationPose
{
    const float smallestScale = 1e-6f;

    /// <summary>
    /// Turns this pose into its difference from another, which <see cref="Add"/> puts on top of any pose. Differences
    /// blend with each other like poses do; a node this pose does not drive has none.
    /// </summary>
    /// <param name="reference">A pose of the same skeleton, such as the first frame of the clip.</param>
    public void Subtract(AnimationPose reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        for (var i = 0; i < Count; i++)
        {
            if (!Driven[i])
            {
                this[i] = Transform.Identity;
                continue;
            }

            Positions[i] -= reference.Positions[i];
            Orientations[i] = Quaternion.Normalize(Quaternion.Inverse(reference.Orientations[i]) * Orientations[i]);
            var scale = reference.Scales[i];
            Scales[i] = new Vector3(Ratio(Scales[i].X, scale.X), Ratio(Scales[i].Y, scale.Y),
                Ratio(Scales[i].Z, scale.Z));
        }

        for (var i = 0; i < Math.Min(MorphWeights.Length, reference.MorphWeights.Length); i++)
        {
            MorphWeights[i] = MorphDriven[i] ? MorphWeights[i] - reference.MorphWeights[i] : 0;
        }
    }

    /// <summary>Adds a difference made by <see cref="Subtract"/>, on the nodes it drives.</summary>
    /// <param name="difference">A difference of the same skeleton.</param>
    /// <param name="weight">How much of it to add.</param>
    /// <param name="mask">Each node's share of <paramref name="weight"/>, or empty for all of it.</param>
    public void Add(AnimationPose difference, float weight, ReadOnlySpan<float> mask = default)
    {
        ArgumentNullException.ThrowIfNull(difference);
        for (var i = 0; i < Count; i++)
        {
            var share = mask.IsEmpty ? weight : weight * mask[i];
            if (!difference.Driven[i] || !(share > 0))
            {
                continue;
            }

            Positions[i] += difference.Positions[i] * share;
            Orientations[i] = Quaternion.Normalize(Orientations[i]
                * Quaternion.Slerp(Quaternion.Identity, difference.Orientations[i], share));
            Scales[i] *= Vector3.Lerp(Vector3.One, difference.Scales[i], share);
            Driven[i] = true;
        }

        AddMorphs(difference, weight, mask);
    }

    void AddMorphs(AnimationPose difference, float weight, ReadOnlySpan<float> mask)
    {
        for (var i = 0; i < Math.Min(MorphWeights.Length, difference.MorphWeights.Length); i++)
        {
            var share = mask.IsEmpty ? weight : weight * mask[MorphChannels[i].Node];
            if (difference.MorphDriven[i] && share > 0)
            {
                MorphWeights[i] += difference.MorphWeights[i] * share;
                MorphDriven[i] = true;
            }
        }
    }

    // A bone hidden by a zero scale has no ratio, so the difference leaves it alone.
    static float Ratio(float value, float reference) => MathF.Abs(reference) > smallestScale ? value / reference : 1;
}
