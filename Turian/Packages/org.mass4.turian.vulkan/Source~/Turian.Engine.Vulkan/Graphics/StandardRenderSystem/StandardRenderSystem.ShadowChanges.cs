namespace Turian.Engine.Core;

/// <summary>
/// Tells the shadow maps what changed: the boxes, old and new, of every caster that moved, appeared, left or looks
/// different, and of those that can move on their own.
/// </summary>
public partial class StandardRenderSystem
{
    // Past this many boxes a frame they merge, which only redraws more.
    const int MaxCasterChanges = 32;

    readonly List<Bounds> casterChanges = new(MaxCasterChanges);
    readonly List<WorldBoundsCache> trackedCasters = [];
    readonly Dictionary<InstancedModelComponent, CasterState> trackedBatches = [];
    readonly List<InstancedModelComponent> goneBatches = [];
    bool castersChangedEverywhere;
    long casterStamp;

    /// <summary>
    /// Whether the last <see cref="TrackCasters"/> found a model that moved, appeared, left or looks different. A new
    /// pose of a skinned model and the sway of a vertex stage do not count.
    /// </summary>
    internal bool GeometryChanged { get; private set; }

    /// <summary>The cascade and cube layers the shadow pass drew in the latest frame.</summary>
    internal int ShadowLayersDrawn { get; set; }

    /// <summary>
    /// Compares this frame's casters with the last ones seen. Call it once after <see cref="Prepare"/>; the changes
    /// add up until <see cref="ForgetCasterChanges"/>.
    /// </summary>
    internal void TrackCasters()
    {
        casterStamp++;
        GeometryChanged = false;
        TrackModels();
        TrackBatches();
    }

    /// <summary>Whether a change since the maps were drawn can show in <paramref name="view"/>.</summary>
    internal bool CastersChanged(in SceneView view)
    {
        if (castersChangedEverywhere)
        {
            return true;
        }

        foreach (var bounds in CollectionsMarshal.AsSpan(casterChanges))
        {
            if (view.Sees(bounds))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Drops the changes, once every map they could reach is up to date.</summary>
    internal void ForgetCasterChanges()
    {
        casterChanges.Clear();
        castersChangedEverywhere = false;
    }

    void TrackModels()
    {
        var order = new DrawOrder();
        foreach (var (component, cache) in CollectionsMarshal.AsSpan(preparedBounds))
        {
            if (component?.ModelInstance is VulkanModel model && cache is not null)
            {
                TrackModel(component, model, cache, ref order);
            }
        }

        DropGoneModels();
    }

    void TrackModel(ModelComponent component, VulkanModel model, WorldBoundsCache cache, ref DrawOrder order)
    {
        var hash = ModelSignature(component, model, cache, ref order);
        ref var state = ref cache.Caster;
        var known = state.Stamp != 0;
        if (!known)
        {
            trackedCasters.Add(cache);
        }

        var skinned = PoseCaster(component);
        var pose = skinned?.PoseVersion ?? 0;
        var changed = !known || state.Signature != hash;
        GeometryChanged |= changed;
        if (changed || state.Pose != pose)
        {
            Replace(ref state, known, skinned?.WorldBounds ?? Union(cache.Bounds), component.CastShadows);
            (state.Signature, state.Pose) = (hash, pose);
        }

        state.Stamp = casterStamp;
    }

    // What the model looks like to the maps; a submesh that deforms on its own counts as changed every frame.
    int ModelSignature(ModelComponent component, VulkanModel model, WorldBoundsCache cache, ref DrawOrder order)
    {
        var signature = new HashCode();
        signature.Add(model);
        signature.Add(cache.Version);
        signature.Add(component.Color);
        signature.Add(component.CustomData);
        signature.Add(component.Node!.RenderLayer);
        var casts = component.CastShadows;
        signature.Add(casts);
        var modelAssetId = component.ModelAssetId;
        for (var i = 0; i < cache.Bounds.Length; i++)
        {
            var material = ResolveDrawMaterial(ref order, modelAssetId,
                model.SubMeshes[cache.Start + i].MaterialIndex, renderList.MaterialFor(component, i));
            signature.Add(material);
            if (casts && Deforms(material))
            {
                CasterChanged(cache.Bounds[i]);
            }
        }

        return signature.ToHashCode();
    }

    void DropGoneModels()
    {
        for (var i = trackedCasters.Count - 1; i >= 0; i--)
        {
            var cache = trackedCasters[i];
            if (cache.Caster.Stamp == casterStamp)
            {
                continue;
            }

            GeometryChanged = true;
            if (cache.Caster.Casts)
            {
                CasterChanged(cache.Caster.Bounds);
            }

            cache.Caster = default;
            trackedCasters[i] = trackedCasters[^1];
            trackedCasters.RemoveAt(trackedCasters.Count - 1);
        }
    }

    // shortcut: a caster outside every shadow view is posed too, test the views when crowds make it show.
    SkinnedInstance? PoseCaster(ModelComponent component)
    {
        if (skinning?.Current(component) is not { } skinned)
        {
            return null;
        }

        skinned.ReadPose();
        skinning.Show(skinned);
        return skinned;
    }

    void TrackBatches()
    {
        foreach (var batch in batches.Gathered)
        {
            TrackBatch(batch.Component, batch.Model);
        }

        DropGoneBatches();
    }

    void TrackBatch(InstancedModelComponent component, VulkanModel model)
    {
        var (hash, deforms) = BatchSignature(component, model);
        var known = trackedBatches.TryGetValue(component, out var state);
        if (!known || state.Signature != hash)
        {
            GeometryChanged = true;
            Replace(ref state, known, component.WorldBounds, component.CastShadows);
            state.Signature = hash;
        }
        else if (deforms && state.Casts)
        {
            CasterChanged(state.Bounds);
        }

        state.Stamp = casterStamp;
        trackedBatches[component] = state;
    }

    (int Hash, bool Deforms) BatchSignature(InstancedModelComponent component, VulkanModel model)
    {
        var signature = new HashCode();
        signature.Add(model);
        signature.Add(component.Version);
        signature.Add(component.Node!.GlobalTransform);
        signature.Add(component.Node.RenderLayer);
        signature.Add(component.CastShadows);
        var deforms = false;
        for (var i = 0; i < model.SubMeshes.Count; i++)
        {
            var material = ResolveMaterial(component.ModelAssetId, model.SubMeshes[i].MaterialIndex,
                component.Material);
            signature.Add(material);
            deforms |= Deforms(material);
        }

        return (signature.ToHashCode(), deforms);
    }

    void DropGoneBatches()
    {
        goneBatches.Clear();
        foreach (var (component, state) in trackedBatches)
        {
            if (state.Stamp != casterStamp)
            {
                GeometryChanged = true;
                if (state.Casts)
                {
                    CasterChanged(state.Bounds);
                }

                goneBatches.Add(component);
            }
        }

        foreach (var component in goneBatches)
        {
            _ = trackedBatches.Remove(component);
        }
    }

    // A vertex stage moves the geometry, and a masked depth stage cuts it, possibly by the renderer's time.
    static bool Deforms(MaterialResource material) =>
        !material.Blended && material.SurfaceProgram is { } program
        && (program.Vertex is not null || (material.Masked && program.Depth is not null));

    void Replace(ref CasterState state, bool known, Bounds bounds, bool casts)
    {
        if (known && state.Casts)
        {
            CasterChanged(state.Bounds);
        }

        if (casts)
        {
            CasterChanged(bounds);
        }

        (state.Bounds, state.Casts) = (bounds, casts);
    }

    void CasterChanged(Bounds bounds)
    {
        if (bounds.IsEmpty)
        {
            castersChangedEverywhere = true;
        }
        else if (casterChanges.Count < MaxCasterChanges)
        {
            casterChanges.Add(bounds);
        }
        else
        {
            casterChanges[^1] = casterChanges[^1].Encapsulate(bounds);
        }
    }

    static Bounds Union(Bounds[] boxes)
    {
        var union = Bounds.Empty;
        foreach (var box in boxes)
        {
            if (box.IsEmpty)
            {
                return Bounds.Empty;
            }

            union = union.Encapsulate(box);
        }

        return union;
    }
}
