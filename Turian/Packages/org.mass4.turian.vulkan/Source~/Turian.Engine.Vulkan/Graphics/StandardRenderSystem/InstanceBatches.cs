namespace Turian.Engine.Core;

/// <summary>
/// GPU copies of <see cref="InstancedModelComponent"/> instances: one device-local buffer per component, refreshed
/// through a per-frame staging ring with only the changed range, and culled as a whole by its aggregate bounds.
/// </summary>
sealed unsafe class InstanceBatches(Vulkan vulkan, DescriptorSetLayout layout, RetiredResources retired) : IDisposable
{
    readonly Dictionary<InstancedModelComponent, InstanceBatch> batches = new(ReferenceEqualityComparer.Instance);
    readonly List<InstancedModelComponent> unseen = [];
    readonly Buffer?[] staging = new Buffer?[SwapChain.MaxFramesInFlight];

    /// <summary>The batches that passed culling in the latest <see cref="Prepare"/>, in scene order.</summary>
    public List<InstanceBatch> Visible { get; } = [];

    /// <summary>Every batch of the latest <see cref="Prepare"/>, which views other than the camera's cull themselves.</summary>
    public List<InstanceBatch> Gathered { get; } = [];

    /// <summary>Whether the latest <see cref="Upload"/> moved a visible batch.</summary>
    public bool HasMotion { get; private set; }

    /// <summary>Whether the latest <see cref="Upload"/> moved this batch, and <see cref="InstanceBatch.Previous"/> holds
    /// its instances before that.</summary>
    /// <param name="batch">A batch of this frame.</param>
    public bool Moved(InstanceBatch batch) => batch.PreviousFrame == retired.Frame;

    /// <summary>Selects the batches to draw this frame and releases those no longer in the scene.</summary>
    /// <param name="components">The active instanced components gathered this frame.</param>
    /// <param name="frustum">The camera frustum planes, or empty to skip culling.</param>
    /// <param name="stats">Receives the submeshes submitted and culled, one per instance and submesh.</param>
    public void Prepare(List<InstancedModelComponent> components, ReadOnlySpan<Plane> frustum,
        ref RenderCullingStats stats)
    {
        Visible.Clear();
        Gathered.Clear();
        foreach (var component in components)
        {
            if (component.ModelInstance is not VulkanModel model || component.Node is null || component.Count == 0)
            {
                continue;
            }

            if (!batches.TryGetValue(component, out var batch))
            {
                batches[component] = batch = new InstanceBatch(component);
            }

            batch.Model = model;
            batch.Continues = batch.LastSeen == retired.Frame - 1;
            batch.LastSeen = retired.Frame;
            Gathered.Add(batch);
            var submeshes = model.SubMeshes.Count * component.Count;
            if (!frustum.IsEmpty && !GeometryUtility.TestPlanesAabb(frustum, component.WorldBounds))
            {
                stats = stats with { Culled = stats.Culled + submeshes };
                continue;
            }

            stats = stats with { Submitted = stats.Submitted + submeshes };
            Visible.Add(batch);
        }

        ReleaseUnseen();
    }

    /// <summary>
    /// Records the copies of every gathered batch's changed instances, ordered after earlier frames' reads of the same
    /// buffers and before this frame's vertex shaders. Must run outside a render pass.
    /// </summary>
    /// <param name="commandBuffer">The frame's command buffer.</param>
    /// <param name="frameIndex">The frame slot, selecting the staging buffer.</param>
    /// <param name="keepsPrevious">Whether visible batches that change keep the instances of the previous frame.</param>
    public void Upload(CommandBuffer commandBuffer, int frameIndex, bool keepsPrevious)
    {
        HasMotion = false;
        if (!PlanUploads(out var total))
        {
            return;
        }

        var slot = frameIndex % staging.Length;
        if (total > 0)
        {
            EnsureStaging(slot, total);
        }

        var instances = total > 0 ? staging[slot]!.AsSpan<InstanceData>() : [];
        Barrier(commandBuffer, PipelineStageFlags.VertexShaderBit | PipelineStageFlags.TransferBit,
            PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
            AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
        if (keepsPrevious)
        {
            KeepPrevious(commandBuffer);
        }

        var offset = 0;
        foreach (var batch in Gathered)
        {
            if (!batch.Pending)
            {
                continue;
            }

            var count = batch.UploadEnd - batch.UploadStart;
            if (count > 0)
            {
                Write(batch, instances.Slice(offset, count));
                Copy(commandBuffer, staging[slot]!, batch, offset, count);
            }

            offset += count;
            Commit(batch);
        }

        Barrier(commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.VertexShaderBit,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
    }

    // Whether any batch changed, and how many instances to send; a batch may shrink without sending one.
    bool PlanUploads(out int total)
    {
        total = 0;
        var pending = false;
        foreach (var batch in Gathered)
        {
            total += PlanUpload(batch);
            pending |= batch.Pending;
        }

        return pending;
    }

    // Only the same instances can be told apart from new ones: a batch that grew, shrank or just appeared has no past.
    void KeepPrevious(CommandBuffer commandBuffer)
    {
        foreach (var batch in Visible)
        {
            if (!batch.Pending || !batch.Continues || batch.Count != batch.Component.Count)
            {
                continue;
            }

            if (batch.Previous is null || batch.Previous.Capacity < batch.Count)
            {
                retired.Retire(batch.Previous);
                batch.Previous = new InstanceBuffer(vulkan, layout, batch.Buffer!.Capacity, hostVisible: false);
            }

            BufferCopy region = new(0, 0, (ulong)batch.Count * InstanceData.Size);
            vulkan.Vk.CmdCopyBuffer(commandBuffer, batch.Buffer!.Buffer.VkBuffer, batch.Previous.Buffer.VkBuffer, 1,
                in region);
            batch.PreviousFrame = retired.Frame;
            HasMotion = true;
        }

        if (HasMotion)
        {
            Barrier(commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit, 0,
                AccessFlags.TransferWriteBit);
        }
    }

    int PlanUpload(InstanceBatch batch)
    {
        var component = batch.Component;
        var node = component.Node!;
        batch.Pending = false;
        var full = EnsureCapacity(batch) || batch.NodeTransform != node.GlobalTransform
                                         || batch.Layer != node.RenderLayer;
        int start, end;
        if (full)
        {
            start = 0;
            end = component.Count;
        }
        else if (!component.TryGetChanges(batch.SyncedVersion, out start, out end))
        {
            return 0;
        }

        batch.UploadStart = start;
        batch.UploadEnd = end;
        batch.Pending = true;
        return end - start;
    }

    /// <summary>Gives the batch a buffer that fits its component; returns true when a new, empty one was allocated.</summary>
    bool EnsureCapacity(InstanceBatch batch)
    {
        var count = batch.Component.Count;
        if (batch.Buffer is { } current && current.Capacity >= count)
        {
            return false;
        }

        retired.Retire(batch.Buffer);
        var capacity = InstanceBuffer.Grow(batch.Buffer?.Capacity ?? 0, count);
        batch.Buffer = new InstanceBuffer(vulkan, layout, capacity, hostVisible: false);
        return true;
    }

    static void Write(InstanceBatch batch, Span<InstanceData> destination)
    {
        var component = batch.Component;
        var node = component.Node!;
        var global = node.GlobalTransform;
        var nodeModel = global.Matrix4X4();
        var nodeNormal = global.NormalMatrix();
        for (var i = 0; i < destination.Length; i++)
        {
            var instance = component[batch.UploadStart + i];
            destination[i] = InstanceData.Create(instance.Transform.Matrix4X4() * nodeModel,
                instance.Transform.NormalMatrix() * nodeNormal, node.RenderLayer, instance.Color,
                instance.CustomData);
        }
    }

    void Copy(CommandBuffer commandBuffer, Buffer source, InstanceBatch batch, int offset, int count)
    {
        BufferCopy region = new()
        {
            SrcOffset = (ulong)offset * InstanceData.Size,
            DstOffset = (ulong)batch.UploadStart * InstanceData.Size,
            Size = (ulong)count * InstanceData.Size,
        };
        vulkan.Vk.CmdCopyBuffer(commandBuffer, source.VkBuffer, batch.Buffer!.Buffer.VkBuffer, 1, in region);
    }

    static void Commit(InstanceBatch batch)
    {
        var component = batch.Component;
        batch.SyncedVersion = component.Version;
        batch.Count = component.Count;
        batch.NodeTransform = component.Node!.GlobalTransform;
        batch.Layer = component.Node.RenderLayer;
        batch.Pending = false;
        component.AcknowledgeChanges();
    }

    void EnsureStaging(int slot, int count)
    {
        var current = staging[slot];
        var capacity = current is null ? 0 : (int)current.InstanceCount;
        if (capacity >= count)
        {
            return;
        }

        retired.Retire(current);
        var buffer = new Buffer(vulkan, InstanceData.Size, (uint)InstanceBuffer.Grow(capacity, count),
            BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        if (buffer.Map() != Result.Success)
        {
            buffer.Dispose();
            throw new VulkanException("Instance staging buffer mapping failed.");
        }

        staging[slot] = buffer;
    }

    void Barrier(CommandBuffer commandBuffer, PipelineStageFlags source, PipelineStageFlags destination,
        AccessFlags sourceAccess, AccessFlags destinationAccess)
    {
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = sourceAccess,
            DstAccessMask = destinationAccess,
        };
        vulkan.Vk.CmdPipelineBarrier(commandBuffer, source, destination, 0, 1, in barrier, 0, null, 0, null);
    }

    void ReleaseUnseen()
    {
        unseen.Clear();
        foreach (var (component, batch) in batches)
        {
            if (retired.Frame - batch.LastSeen > SwapChain.MaxFramesInFlight)
            {
                unseen.Add(component);
            }
        }

        foreach (var component in unseen)
        {
            retired.Retire(batches[component].Buffer);
            retired.Retire(batches[component].Previous);
            batches.Remove(component);
        }
    }

    /// <summary>Releases every buffer; the caller has waited for the device to go idle.</summary>
    public void Dispose()
    {
        foreach (var batch in batches.Values)
        {
            batch.Buffer?.Dispose();
            batch.Previous?.Dispose();
        }

        batches.Clear();
        Visible.Clear();
        Gathered.Clear();
        foreach (var buffer in staging)
        {
            buffer?.Dispose();
        }

        Array.Clear(staging);
    }
}

/// <summary>One <see cref="InstancedModelComponent"/>'s GPU copy and the state it was last uploaded from.</summary>
/// <param name="component">The component the batch draws.</param>
sealed class InstanceBatch(InstancedModelComponent component)
{
    /// <summary>The component the batch draws.</summary>
    public InstancedModelComponent Component { get; } = component;

    /// <summary>The model resolved for the current frame.</summary>
    public VulkanModel Model { get; set; } = null!;

    /// <summary>The device-local instance buffer, or null before the first upload.</summary>
    public InstanceBuffer? Buffer { get; set; }

    /// <summary>The instances before the latest upload, once one was kept.</summary>
    public InstanceBuffer? Previous { get; set; }

    /// <summary>The frame <see cref="Previous"/> was kept in, or -1 for none.</summary>
    public long PreviousFrame { get; set; } = -1;

    /// <summary>Whether the component was gathered in the previous frame too.</summary>
    public bool Continues { get; set; }

    /// <summary>The component version last uploaded, or -1 for none.</summary>
    public int SyncedVersion { get; set; } = -1;

    /// <summary>The number of instances last uploaded, which is what a draw may read.</summary>
    public int Count { get; set; }

    /// <summary>The node transform baked into the uploaded instances.</summary>
    public Transform NodeTransform { get; set; }

    /// <summary>The render layer baked into the uploaded instances.</summary>
    public int Layer { get; set; } = -1;

    /// <summary>The frame the component was last gathered in.</summary>
    public long LastSeen { get; set; }

    /// <summary>Whether this frame records an upload, of the range from <see cref="UploadStart"/>.</summary>
    public bool Pending { get; set; }

    /// <summary>The first instance this frame uploads.</summary>
    public int UploadStart { get; set; }

    /// <summary>One past the last instance this frame uploads.</summary>
    public int UploadEnd { get; set; }
}
