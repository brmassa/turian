namespace Turian.Engine.Core;

/// <summary>
/// PBR forward render system. Binds the global UBO at set 0, the material descriptor set at set 1 and the
/// per-instance data at set 2. Materials come from the model's material slots, falling back to a default material
/// for submeshes that declare none. Opaque draws are sorted by material, model, then submesh, so each is bound once per
/// run and every run of the same submesh becomes one instanced draw. Blended materials draw last, farthest first, on a
/// transparent pipeline; <see cref="InstancedModelComponent"/> batches draw from their own instance buffers.
/// </summary>
public partial class StandardRenderSystem : IDisposable
{
    readonly Vulkan vulkan;
    readonly Dictionary<(ScenePass Pass, string? Surface, bool Masked, bool Blended), StandardPipeline> pipelines = [];
    PipelineLayout pipelineLayout;
    readonly MaterialDescriptorContext materials;
    readonly RenderList renderList = new();
    readonly Dictionary<(Guid Model, int Index), MaterialAsset> derivedMaterials = [];
    readonly Dictionary<Guid, MaterialAsset> overrideMaterials = [];
    readonly ConditionalWeakTable<ModelComponent, WorldBoundsCache> worldBounds = [];
    readonly List<(ModelComponent? Component, WorldBoundsCache? Bounds)> preparedBounds = [];
    readonly Plane[] frustumPlanes = new Plane[6];
    float elapsedSeconds;
    readonly Silk.NET.Vulkan.DescriptorSetLayout globalLayout;
    IOcclusionCuller? occlusion;
    OcclusionDraw[] candidates = [];
    bool indirect;
    readonly DescriptorSetLayout instanceLayout;
    readonly RetiredResources retired = new();
    readonly InstanceBatches batches;
    readonly InstanceBuffer?[] frameInstances = new InstanceBuffer?[SwapChain.MaxFramesInFlight];

    /// <summary>Optional visibility factory; the installed Brick is discovered when no factory is supplied.</summary>
    public IOcclusionCullingFactory? OcclusionCullingFactory { get; set; }

    /// <summary>Enables the optional GPU visibility pass for this view; disabled by default.</summary>
    public bool UseOcclusionCulling { get; set; }

    /// <summary>Counts from the latest completed visibility pass, which may lag by the frame slot count.</summary>
    public RenderCullingStats OcclusionStats => occlusion?.CompletedStats ?? default;

    /// <summary>Bytes allocated for optional visibility resources.</summary>
    public ulong OcclusionAllocatedBytes => occlusion?.AllocatedBytes ?? 0;

    /// <summary>Gets or sets whether submeshes outside the camera frustum are rejected before material resolution.</summary>
    public bool UseFrustumCulling { get; set; } = true;

    /// <summary>Gets the submitted and culled submesh counts from the latest prepared frame.</summary>
    public RenderCullingStats CullingStats { get; private set; }

    /// <summary>Enables optional draw and material accounting for this view.</summary>
    public bool CollectStatistics { get; set; }

    /// <summary>Submitted standard geometry counts from the latest instrumented frame.</summary>
    public RenderFrameStats FrameStats { get; private set; }

    /// <summary>The active lights of the latest prepared frame, in slot order.</summary>
    internal IReadOnlyList<LightComponent> Lights => renderList.Lights;

    /// <summary>Creates the renderer; its pipelines are built when a material first draws.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="assets">The asset database materials and textures are read from.</param>
    /// <param name="globalSetLayout">The layout of set 0.</param>
    /// <param name="lightingSetLayout">The layout of set 3.</param>
    internal StandardRenderSystem(
        Vulkan vulkan,
        AssetDatabase assets,
        Silk.NET.Vulkan.DescriptorSetLayout globalSetLayout,
        Silk.NET.Vulkan.DescriptorSetLayout lightingSetLayout
    )
    {
        this.vulkan = vulkan;
        globalLayout = globalSetLayout;
        materials = new MaterialDescriptorContext(vulkan, assets);
        OcclusionCullingFactory = OcclusionCullers.Find();
        UseOcclusionCulling = OcclusionCullingFactory?.IsEnabled(assets) ?? false;
        instanceLayout = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device)
            .AddBinding(0, DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit)
            .Build();
        batches = new InstanceBatches(vulkan, instanceLayout, retired);
        CreatePipelineLayout(globalSetLayout, lightingSetLayout);
    }

    /// <summary>Gathers and culls the scene and fills the light slots of <paramref name="ubo"/>.</summary>
    /// <param name="frameInfo">The frame to render.</param>
    /// <param name="ubo">The global UBO about to be uploaded.</param>
    internal void Prepare(FrameInfo frameInfo, GlobalUbo ubo)
    {
        ArgumentNullException.ThrowIfNull(ubo);

        elapsedSeconds += frameInfo.FrameTime;
        ubo.SetTime(elapsedSeconds);
        renderList.Gather(frameInfo.Root, frameInfo.Camera.CullingMask, frameInfo.NodeFilter,
            frameInfo.ExtraRoot, frameInfo.MaterialOverride);
        UpdateLights(renderList.Lights, ubo);
        cameraView = frameInfo.Camera.GetViewMatrix();
        if (UseFrustumCulling && (renderList.Models.Count != 0 || renderList.InstancedModels.Count != 0))
        {
            GeometryUtility.CalculateFrustumPlanes(cameraView * frameInfo.Camera.GetProjectionMatrix(), frustumPlanes);
        }

        CullingStats = default;
        retired.NextFrame();
        casters.Clear();
        casterFrame = null;
        hasMovers = false;
        skinning?.BeginFrame();
        BuildDraws(cameraView);
        skinning?.ReleaseUnseen();
        var stats = CullingStats;
        batches.Prepare(renderList.InstancedModels, UseFrustumCulling ? frustumPlanes : [], ref stats);
        CullingStats = stats;
        indirect = false;
    }

    /// <summary>Records the instance uploads and the optional occlusion pass, outside any render pass.</summary>
    internal void UploadBatches(FrameInfo frameInfo)
    {
        batches.Upload(frameInfo.CommandBuffer, frameInfo.FrameIndex, TracksMotion);
        skinning?.Record(frameInfo.CommandBuffer, frameInfo.FrameIndex, TracksMotion);
        CullOccluded(frameInfo);
    }

    void CullOccluded(FrameInfo frameInfo)
    {
        // Indirect commands start at their own instance; without that feature the CPU-culled draws stay direct.
        if (!UseOcclusionCulling || !vulkan.Device.SupportsDrawIndirectFirstInstance
                                 || renderList.Draws.Count == 0)
        {
            return;
        }

        occlusion ??= CreateOcclusionCuller();
        if (occlusion is null)
        {
            return;
        }

        FillOcclusionCandidates();
        indirect = occlusion.Record(frameInfo, candidates.AsSpan(0, renderList.Draws.Count));
    }

    IOcclusionCuller? CreateOcclusionCuller() =>
        (OcclusionCullingFactory ?? OcclusionCullers.Find())?.Create(vulkan, globalLayout);

    void FillOcclusionCandidates()
    {
        var count = renderList.Draws.Count;
        if (candidates.Length < count)
        {
            candidates = new OcclusionDraw[count];
        }

        for (var i = 0; i < count; i++)
        {
            var draw = renderList.Draws[i];
            candidates[i] = new OcclusionDraw(draw.Model, draw.SubMesh, draw.ModelMatrix, draw.WorldBounds,
                draw is { Blended: false, Material: { Masked: false, SurfaceProgram: null } });
        }
    }

    void BuildDraws(Matrix4x4 view)
    {
        AddModels(renderList.Draws, view, cull: UseFrustumCulling);
        renderList.Sort();
        CullingStats = CullingStats with { Submitted = renderList.Draws.Count };
    }

    // The camera's list is culled and counted; the caster list holds every opaque and masked submesh.
    void AddModels(List<DrawItem> target, Matrix4x4 view, bool cull)
    {
        while (preparedBounds.Count < renderList.Models.Count)
        {
            preparedBounds.Add(default);
        }

        if (preparedBounds.Count > renderList.Models.Count)
        {
            preparedBounds.RemoveRange(renderList.Models.Count, preparedBounds.Count - renderList.Models.Count);
        }

        var order = new DrawOrder();
        var bounds = CollectionsMarshal.AsSpan(preparedBounds);
        for (var i = 0; i < renderList.Models.Count; i++)
        {
            var component = renderList.Models[i];
            if (component.ModelInstance is VulkanModel model && component.Node is { } node)
            {
                ref var entry = ref bounds[i];
                if (!ReferenceEquals(entry.Component, component))
                {
                    entry = (component, worldBounds.GetValue(component, static _ => new WorldBoundsCache()));
                }

                AddDraws(target, component, model, node.GlobalTransform, entry.Bounds!, view, cull, ref order);
            }
            else
            {
                bounds[i] = default;
            }
        }
    }

    void AddDraws(List<DrawItem> target, ModelComponent component, VulkanModel model, Transform global,
        WorldBoundsCache cached, Matrix4x4 view, bool cull, ref DrawOrder order)
    {
        var (start, last) = SubMeshRange(component, model);
        cached.Update(model, global, start, Math.Max(0, last - start), retired.Frame);
        // Every view of a frame draws the pose the camera's pass, which runs first, has bound.
        var camera = ReferenceEquals(target, renderList.Draws);
        var skinned = SkinnedView(component, model, cached, start, last, camera);
        model = skinned?.Model ?? model;
        UseModel(ref order, model);
        var submitted = target.Count;
        for (var i = start; i < last; i++)
        {
            var bounds = DrawBounds(skinned, cached, i - start);
            if (cull && IsOutOfView(bounds))
            {
                continue;
            }

            AddDraw(target, component, model, i, i - start, cached, bounds, view, camera, ref order);
        }

        if (camera && target.Count > submitted)
        {
            ShowDrawn(skinned, cached);
        }
    }

    void ShowDrawn(SkinnedInstance? skinned, WorldBoundsCache cached)
    {
        hasMovers |= cached.Moved || skinned is not null;
        if (skinned is not null)
        {
            skinning!.Show(skinned);
        }
    }

    // Only the camera's list takes blended submeshes: the other views cast shadows.
    void AddDraw(List<DrawItem> target, ModelComponent component, VulkanModel model, int subMesh, int slot,
        WorldBoundsCache cached, Bounds bounds, Matrix4x4 view, bool camera, ref DrawOrder order)
    {
        var material = ResolveDrawMaterial(ref order, component.ModelAssetId, model.SubMeshes[subMesh].MaterialIndex,
            renderList.MaterialFor(component, slot));
        if (!material.Blended || camera)
        {
            target.Add(Draw(component, model, subMesh, material, cached, bounds, view, target.Count, in order));
        }
    }

    SkinnedInstance? SkinnedView(ModelComponent component, VulkanModel model, WorldBoundsCache cached, int start,
        int last, bool camera) =>
        camera ? Skin(component, model, cached.ModelMatrix, start, last) : skinning?.Current(component);

    void UseModel(ref DrawOrder order, VulkanModel model)
    {
        if (!ReferenceEquals(order.Model, model))
        {
            order.Model = model;
            order.ModelOrder = renderList.OrderOf(model);
        }
    }

    // A deformed model is culled by its posed box, when it has one.
    static Bounds DrawBounds(SkinnedInstance? skinned, WorldBoundsCache cached, int slot) =>
        skinned is { WorldBounds.IsEmpty: false } ? skinned.WorldBounds : cached.Bounds[slot];

    // Counts what it culls.
    bool IsOutOfView(Bounds bounds)
    {
        if (GeometryUtility.TestPlanesAabb(frustumPlanes, bounds))
        {
            return false;
        }

        CullingStats = CullingStats with { Culled = CullingStats.Culled + 1 };
        return true;
    }

    static (int Start, int Last) SubMeshRange(ModelComponent component, VulkanModel model) =>
        component.TryGetSubMeshRange(out var start, out var count)
            ? (start, Math.Min(start + count, model.SubMeshes.Count))
            : (0, model.SubMeshes.Count);

    static DrawItem Draw(ModelComponent component, VulkanModel model, int subMesh, MaterialResource material,
        WorldBoundsCache cached, Bounds bounds, Matrix4x4 view, int sequence, in DrawOrder order)
    {
        var blended = material.Blended;
        var depth = blended ? Vector3.Transform(bounds.Center, view).Z : 0f;
        return new DrawItem(model, subMesh, material, cached.ModelMatrix, cached.NormalMatrix,
            RenderList.SortKey(order.MaterialOrder, order.ModelOrder), sequence, bounds, component.Node!.RenderLayer,
            component.Color, component.CustomData, blended, depth, order.PipelineOrder, component.CastShadows, cached);
    }

    // Consecutive draws of one model and material slot reuse the previous resolution within a BuildDraws call.
    MaterialResource ResolveDrawMaterial(ref DrawOrder order, Guid modelAssetId, int? materialIndex,
        AssetReference<MaterialAsset>? overrideReference)
    {
        if (order.Material is { } resolved && order.MaterialModelId == modelAssetId &&
            order.MaterialIndex == materialIndex && ReferenceEquals(order.MaterialOverride, overrideReference))
        {
            return resolved;
        }

        var material = ResolveMaterial(modelAssetId, materialIndex, overrideReference);
        if (!ReferenceEquals(order.Material, material))
        {
            order.Material = material;
            order.MaterialOrder = renderList.OrderOf(material);
            order.PipelineOrder = renderList.OrderOf(PipelineFor(material));
        }

        order.MaterialModelId = modelAssetId;
        order.MaterialIndex = materialIndex;
        order.MaterialOverride = overrideReference;
        return material;
    }

    struct DrawOrder
    {
        public VulkanModel? Model;
        public int ModelOrder;
        public MaterialResource? Material;
        public int MaterialOrder;
        public int PipelineOrder;
        public Guid MaterialModelId;
        public int? MaterialIndex;
        public AssetReference<MaterialAsset>? MaterialOverride;
    }

    void Bind(CommandBuffer commandBuffer, ref RecordState state, VulkanModel model, MaterialResource material)
    {
        // Every pipeline shares one layout, so the sets bound at frame start stay valid across the switch.
        var next = PipelineFor(material, state.Pass);
        if (!ReferenceEquals(next, state.Pipeline))
        {
            next.Bind(commandBuffer);
            state.Pipeline = next;
            state.PipelineBinds++;
        }

        if (!ReferenceEquals(material, state.Material))
        {
            BindMaterial(commandBuffer, material);
            state.Material = material;
            state.MaterialBinds++;
        }

        if (!ReferenceEquals(model, state.Model))
        {
            model.Bind(commandBuffer);
            state.Model = model;
        }
    }

    InstanceBuffer FrameInstances(InstanceBuffer?[] buffers, int frameIndex, int count)
    {
        var slot = frameIndex % buffers.Length;
        var current = buffers[slot];
        if (current is not null && current.Capacity >= count)
        {
            return current;
        }

        retired.Retire(current);
        var capacity = InstanceBuffer.Grow(current?.Capacity ?? 0, count);
        return buffers[slot] = new InstanceBuffer(vulkan, instanceLayout, capacity, hostVisible: true);
    }

    static void WriteInstances(Span<InstanceData> destination, ReadOnlySpan<DrawItem> draws)
    {
        for (var i = 0; i < draws.Length; i++)
        {
            ref readonly var draw = ref draws[i];
            destination[i] = InstanceData.Create(draw.ModelMatrix, draw.NormalMatrix, draw.RenderLayer, draw.Color,
                draw.CustomData);
        }
    }

    unsafe void BindInstances(CommandBuffer commandBuffer, DescriptorSet set) =>
        vulkan.Vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, pipelineLayout, 2, 1, in set, 0,
            null);

    unsafe void BindMaterial(CommandBuffer commandBuffer, MaterialResource material)
    {
        var materialSet = material.DescriptorSet;
        vulkan.Vk.CmdBindDescriptorSets(
            commandBuffer,
            PipelineBindPoint.Graphics,
            pipelineLayout,
            firstSet: 1,
            descriptorSetCount: 1,
            in materialSet,
            0,
            null
        );
    }

    /// <summary>
    /// Resolves the material for one submesh: an override slot first, then the child material
    /// the importer derived from the source file, then the default material. Material handles are kept per id, so
    /// steady frames neither allocate nor re-derive ids.
    /// </summary>
    MaterialResource ResolveMaterial(
        Guid modelAssetId,
        int? materialIndex,
        AssetReference<MaterialAsset>? overrideReference) =>
        OverrideMaterial(overrideReference) ?? DerivedMaterial(modelAssetId, materialIndex) ?? materials.DefaultMaterial;

    MaterialResource? OverrideMaterial(AssetReference<MaterialAsset>? reference)
    {
        if (reference is not { IsEmpty: false })
        {
            return null;
        }

        if (!overrideMaterials.TryGetValue(reference.AssetId, out var handle))
        {
            overrideMaterials[reference.AssetId] = handle = new MaterialAsset { Id = reference.AssetId };
        }

        return handle.GetContent(materials);
    }

    MaterialResource? DerivedMaterial(Guid modelAssetId, int? materialIndex)
    {
        if (modelAssetId == Guid.Empty || materialIndex is not { } index)
        {
            return null;
        }

        if (!derivedMaterials.TryGetValue((modelAssetId, index), out var handle))
        {
            var id = AssetIdFactory.Derive(modelAssetId, $"material:{index}");
            derivedMaterials[(modelAssetId, index)] = handle = new MaterialAsset { Id = id };
        }

        return handle.GetContent(materials);
    }

    /// <inheritdoc />
    public unsafe void Dispose()
    {
        renderList.Reset();
        occlusion?.Dispose();
        batches.Dispose();
        skinning?.Dispose();
        foreach (var instances in (InstanceBuffer?[])[.. frameInstances, .. casterInstances, .. previousInstances])
        {
            instances?.Dispose();
        }

        retired.Dispose();
        instanceLayout.Dispose();
        worldBounds.Clear();
        preparedBounds.Clear();
        derivedMaterials.Clear();
        overrideMaterials.Clear();
        foreach (var pipeline in pipelines.Values)
        {
            pipeline.Dispose();
        }

        pipelines.Clear();
        materials.Dispose();
        vulkan.Vk.DestroyPipelineLayout(vulkan.Device.VkDevice, pipelineLayout, null);
        GC.SuppressFinalize(this);
    }

}
