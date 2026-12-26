namespace Turian.Engine.Core;

/// <summary>The local transform of every node of a skeleton, kept in arrays so it can be reused each frame.</summary>
[PublicAPI]
public sealed partial class AnimationPose
{
    float[]? totals;
    float[]? morphTotals;

    /// <summary>Makes a pose for a skeleton of <paramref name="count"/> nodes.</summary>
    /// <param name="count">The number of nodes.</param>
    public AnimationPose(int count)
        : this(count, [])
    {
    }

    /// <summary>Makes a pose that also holds morph target weights.</summary>
    /// <param name="count">The number of nodes.</param>
    /// <param name="morphChannels">The weights held; poses mixed together must share it.</param>
    public AnimationPose(int count, IReadOnlyList<MorphChannel> morphChannels)
    {
        ArgumentNullException.ThrowIfNull(morphChannels);
        MorphChannels = morphChannels;
        MorphWeights = new float[morphChannels.Count];
        MorphDriven = new bool[morphChannels.Count];
        Positions = new Vector3[count];
        Orientations = new Quaternion[count];
        Scales = new Vector3[count];
        Driven = new bool[count];
    }

    /// <summary>Gets the number of nodes.</summary>
    public int Count => Positions.Length;

    /// <summary>Gets each node's position relative to its parent.</summary>
    public Vector3[] Positions { get; }

    /// <summary>Gets each node's orientation relative to its parent.</summary>
    public Quaternion[] Orientations { get; }

    /// <summary>Gets each node's scale relative to its parent.</summary>
    public Vector3[] Scales { get; }

    /// <summary>
    /// Gets which nodes something animates. Only those are written to the scene, so whatever fills a pose must mark
    /// them.
    /// </summary>
    public bool[] Driven { get; }

    /// <summary>Gets what each entry of <see cref="MorphWeights"/> is the weight of.</summary>
    public IReadOnlyList<MorphChannel> MorphChannels { get; }

    /// <summary>Gets each morph target's weight.</summary>
    public float[] MorphWeights { get; }

    /// <summary>Gets which morph weights something animates; only those are written to the meshes.</summary>
    public bool[] MorphDriven { get; }

    /// <summary>Gets or sets one node's local transform.</summary>
    /// <param name="node">The node's index.</param>
    public Transform this[int node]
    {
        get => new() { Position = Positions[node], Orientation = Orientations[node], Scale = Scales[node] };
        set
        {
            Positions[node] = value.Position;
            Orientations[node] = value.Orientation;
            Scales[node] = value.Scale;
        }
    }

    /// <summary>Puts every node at its rest transform, with none driven.</summary>
    /// <param name="skeleton">The skeleton the pose belongs to.</param>
    public void Reset(SkeletonAsset skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        for (var i = 0; i < Count; i++)
        {
            this[i] = skeleton.Rest[i];
        }

        Array.Clear(Driven);
        for (var i = 0; i < MorphWeights.Length; i++)
        {
            MorphWeights[i] = MorphChannels[i].Rest;
        }

        Array.Clear(MorphDriven);
    }

    /// <summary>Copies another pose of the same skeleton.</summary>
    /// <param name="other">The pose to copy.</param>
    public void CopyFrom(AnimationPose other)
    {
        ArgumentNullException.ThrowIfNull(other);
        other.Positions.CopyTo(Positions, 0);
        other.Orientations.CopyTo(Orientations, 0);
        other.Scales.CopyTo(Scales, 0);
        other.Driven.CopyTo(Driven, 0);
        other.MorphWeights.AsSpan(0, Math.Min(MorphWeights.Length, other.MorphWeights.Length)).CopyTo(MorphWeights);
        other.MorphDriven.AsSpan(0, Math.Min(MorphDriven.Length, other.MorphDriven.Length)).CopyTo(MorphDriven);
    }

    /// <summary>Moves this pose towards another, along the shorter arc for orientations.</summary>
    /// <param name="other">A pose of the same skeleton.</param>
    /// <param name="weight">0 keeps this pose; 1 takes the other one.</param>
    /// <param name="mask">Each node's share of <paramref name="weight"/>, or empty for all of it.</param>
    public void Blend(AnimationPose other, float weight, ReadOnlySpan<float> mask = default)
    {
        ArgumentNullException.ThrowIfNull(other);
        BlendNodes(other, weight, mask);
        BlendMorphs(other, weight, mask);
    }

    static float Share(float weight, ReadOnlySpan<float> mask, int node) => mask.IsEmpty ? weight : weight * mask[node];

    void BlendNodes(AnimationPose other, float weight, ReadOnlySpan<float> mask)
    {
        for (var i = 0; i < Count; i++)
        {
            var share = Share(weight, mask, i);
            if (!mask.IsEmpty && !(share > 0))
            {
                continue;
            }

            Positions[i] = Vector3.Lerp(Positions[i], other.Positions[i], share);
            Orientations[i] = Quaternion.Lerp(Orientations[i], other.Orientations[i], share);
            Scales[i] = Vector3.Lerp(Scales[i], other.Scales[i], share);
            Driven[i] |= other.Driven[i];
        }
    }

    void BlendMorphs(AnimationPose other, float weight, ReadOnlySpan<float> mask)
    {
        for (var i = 0; i < Math.Min(MorphWeights.Length, other.MorphWeights.Length); i++)
        {
            var share = Share(weight, mask, MorphChannels[i].Node);
            MorphWeights[i] += (other.MorphWeights[i] - MorphWeights[i]) * share;
            MorphDriven[i] |= other.MorphDriven[i] && share > 0;
        }
    }

    /// <summary>
    /// Empties the pose to mix several into it: call <see cref="Accumulate"/> for each, then <see cref="EndBlend"/>.
    /// </summary>
    public void BeginBlend()
    {
        totals ??= new float[Count];
        Array.Clear(totals);
        Array.Clear(Positions);
        Array.Clear(Orientations);
        Array.Clear(Scales);
        Array.Clear(Driven);
        morphTotals ??= new float[MorphWeights.Length];
        Array.Clear(morphTotals);
        Array.Clear(MorphWeights);
        Array.Clear(MorphDriven);
    }

    /// <summary>Adds a weighted pose to the mix.</summary>
    /// <param name="other">A pose of the same skeleton.</param>
    /// <param name="weight">Its weight, relative to the others.</param>
    /// <param name="mask">Each node's share of <paramref name="weight"/>, or empty for all of it.</param>
    public void Accumulate(AnimationPose other, float weight, ReadOnlySpan<float> mask = default)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (totals is null)
        {
            throw new InvalidOperationException("Call BeginBlend first.");
        }

        AccumulateMorphs(other, weight, mask);
        AccumulateNodes(other, weight, mask);
    }

    void AccumulateMorphs(AnimationPose other, float weight, ReadOnlySpan<float> mask)
    {
        for (var i = 0; i < Math.Min(MorphWeights.Length, other.MorphWeights.Length); i++)
        {
            var share = Share(weight, mask, MorphChannels[i].Node);
            if (share > 0)
            {
                MorphWeights[i] += other.MorphWeights[i] * share;
                morphTotals![i] += share;
                MorphDriven[i] |= other.MorphDriven[i];
            }
        }
    }

    void AccumulateNodes(AnimationPose other, float weight, ReadOnlySpan<float> mask)
    {
        for (var i = 0; i < Count; i++)
        {
            var share = Share(weight, mask, i);
            if (!(share > 0))
            {
                continue;
            }

            // q and -q are one rotation; summing across hemispheres would cancel them out.
            var sign = Quaternion.Dot(Orientations[i], other.Orientations[i]) < 0 ? -share : share;
            Orientations[i] += other.Orientations[i] * sign;
            Positions[i] += other.Positions[i] * share;
            Scales[i] += other.Scales[i] * share;
            totals![i] += share;
            Driven[i] |= other.Driven[i];
        }
    }

    /// <summary>Finishes the mix; a node nothing was added to is left at rest.</summary>
    /// <param name="skeleton">The skeleton the pose belongs to.</param>
    public void EndBlend(SkeletonAsset skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        if (totals is null)
        {
            throw new InvalidOperationException("Call BeginBlend first.");
        }

        for (var i = 0; i < MorphWeights.Length; i++)
        {
            MorphWeights[i] = morphTotals![i] > 0 ? MorphWeights[i] / morphTotals[i] : MorphChannels[i].Rest;
        }

        for (var i = 0; i < Count; i++)
        {
            if (!(totals[i] > 0))
            {
                this[i] = skeleton.Rest[i];
                continue;
            }

            Positions[i] /= totals[i];
            Scales[i] /= totals[i];
            Orientations[i] = Quaternion.Normalize(Orientations[i]);
        }
    }
}
