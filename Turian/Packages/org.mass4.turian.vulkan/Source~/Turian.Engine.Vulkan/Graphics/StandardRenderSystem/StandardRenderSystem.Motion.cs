namespace Turian.Engine.Core;

/// <summary>Redrawing of what moved since the previous frame, for the motion map.</summary>
public partial class StandardRenderSystem
{
    readonly InstanceBuffer?[] previousInstances = new InstanceBuffer?[SwapChain.MaxFramesInFlight];
    bool hasMovers;

    /// <summary>Whether the frame keeps what <see cref="RecordMotion"/> needs of the one before.</summary>
    internal bool TracksMotion { get; set; }

    /// <summary>The layout of the instance sets <see cref="RecordMotion"/> binds.</summary>
    internal DescriptorSetLayout InstanceLayout => instanceLayout;

    /// <summary>Whether something the camera draws may have moved since the previous frame.</summary>
    internal bool HasMotion => hasMovers || batches.HasMotion;

    /// <summary>
    /// Records the camera's opaque and masked geometry that moved, after <see cref="RecordPrepass"/> in the same frame,
    /// with its instances of now and a frame ago at sets 1 and 2 of <paramref name="layout"/>.
    /// </summary>
    internal void RecordMotion(CommandBuffer commandBuffer, int frameSlot, PipelineLayout layout)
    {
        if (hasMovers)
        {
            RecordMovers(commandBuffer, frameSlot, layout);
        }

        foreach (var batch in batches.Visible)
        {
            if (batches.Moved(batch))
            {
                RecordMovedBatch(commandBuffer, batch, layout);
            }
        }
    }

    void RecordMovers(CommandBuffer commandBuffer, int frameSlot, PipelineLayout layout)
    {
        var draws = CollectionsMarshal.AsSpan(renderList.Draws)[..firstBlended];
        if (draws.IsEmpty)
        {
            return;
        }

        var previous = FrameInstances(previousInstances, frameSlot, draws.Length);
        BindMotionSets(commandBuffer, layout, frameInstances[frameSlot % frameInstances.Length]!, previous);
        for (var start = 0; start < draws.Length;)
        {
            var end = start;
            while (end < draws.Length && IsMover(draws[end]) && ReferenceEquals(draws[end].Model, draws[start].Model)
                   && draws[end].SubMesh == draws[start].SubMesh)
            {
                previous.Instances[end].Model = draws[end].Placement!.PreviousModelMatrix;
                end++;
            }

            if (end > start)
            {
                DrawMoved(commandBuffer, draws[start].Model, draws[start].SubMesh, end - start, start);
            }

            start = Math.Max(end, start + 1);
        }
    }

    bool IsMover(in DrawItem draw) =>
        (draw.Model.PreviousVertices is not null || draw.Placement is { Moved: true }) && InPrepass(draw.Material);

    void RecordMovedBatch(CommandBuffer commandBuffer, InstanceBatch batch, PipelineLayout layout)
    {
        BindMotionSets(commandBuffer, layout, batch.Buffer!, batch.Previous!);
        for (var i = 0; i < batch.Model.SubMeshes.Count; i++)
        {
            var material = ResolveMaterial(batch.Component.ModelAssetId, batch.Model.SubMeshes[i].MaterialIndex,
                batch.Component.Material);
            if (!material.Blended && InPrepass(material))
            {
                DrawMoved(commandBuffer, batch.Model, i, batch.Count, 0);
            }
        }
    }

    unsafe void DrawMoved(CommandBuffer commandBuffer, VulkanModel model, int subMesh, int count, int first)
    {
        model.Bind(commandBuffer);
        var previous = (model.PreviousVertices ?? model.VertexBuffer).VkBuffer;
        ulong offset = 0;
        vulkan.Vk.CmdBindVertexBuffers(commandBuffer, 1, 1, &previous, &offset);
        model.DrawSubMesh(commandBuffer, subMesh, (uint)count, (uint)first);
    }

    unsafe void BindMotionSets(CommandBuffer commandBuffer, PipelineLayout layout, InstanceBuffer now,
        InstanceBuffer before)
    {
        var sets = stackalloc[] { now.Set, before.Set };
        vulkan.Vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, layout, 1, 2, sets, 0, null);
    }
}
