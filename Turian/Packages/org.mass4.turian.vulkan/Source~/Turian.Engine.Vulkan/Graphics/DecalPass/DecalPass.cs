namespace Turian.Engine.Core;

/// <summary>
/// Draws decals after a render target's scene. The scene's multisampled depth is resolved to one sample first, in a
/// subpass of its own, so the decal shader reads a plain depth texture. Each decal is the back faces of its box, blended
/// over the colour with the depth it reconstructs. The pass only needs the target's depth view and colour view, so the
/// swap chain and the offscreen viewport share it.
/// </summary>
sealed unsafe partial class DecalPass : IDisposable
{
    // The box is 12 triangles of 3 vertices, each a position in world space.
    const int BoxVertices = 36;

    // Vulkan requires 128 bytes of push constants to be available: the view-projection and the NDC-to-local matrix.
    const uint PushSize = 128;

    /// <summary>Decals drawn per frame slot. shortcut: decals past this count are skipped, raise it when a scene needs more.</summary>
    public const int Capacity = 256;

    readonly Vulkan vulkan;
    readonly Vk vk;
    readonly Silk.NET.Vulkan.DescriptorSetLayout globalLayout;
    readonly DecalSlot[] slots;
    readonly Vector3[] corners = new Vector3[Capacity * BoxVertices];
    readonly Dictionary<(MaterialResource Material, ulong Pass), StandardPipeline> pipelines = [];
    readonly Dictionary<(Format Format, ImageLayout Layout), RenderPass> colorPasses = [];
    readonly DescriptorSetLayout depthLayout;
    readonly DescriptorPool depthPool;
    readonly PipelineLayout pipelineLayout;
    RenderPass resolvePass;
    Format resolveFormat;
    SampleCountFlags resolveSamples;

    /// <summary>Creates the pass's layouts and pools. The frame's global set layout supplies set 0.</summary>
    /// <param name="vulkan">The Vulkan context the pass records into.</param>
    /// <param name="globalLayout">The global descriptor set layout, which binds the UBO the decal shader reads for time.</param>
    /// <param name="slotCount">How many frame slots the pass keeps resources for, one per frame in flight.</param>
    public DecalPass(Vulkan vulkan, Silk.NET.Vulkan.DescriptorSetLayout globalLayout, int slotCount)
    {
        ArgumentNullException.ThrowIfNull(vulkan);
        ArgumentOutOfRangeException.ThrowIfLessThan(slotCount, 1);
        this.vulkan = vulkan;
        vk = vulkan.Vk;
        this.globalLayout = globalLayout;
        slots = new DecalSlot[slotCount];
        for (var i = 0; i < slots.Length; i++)
        {
            slots[i] = new DecalSlot(vulkan);
        }

        depthLayout = new DescriptorSetLayoutBuilder(vk, vulkan.Device)
            .AddBinding(0, DescriptorType.SampledImage, ShaderStageFlags.FragmentBit)
            .Build();
        depthPool = new DescriptorPoolBuilder(vk, vulkan.Device)
            .SetMaxSets((uint)slotCount)
            .AddPoolSize(DescriptorType.SampledImage, (uint)slotCount)
            .Build();
        pipelineLayout = CreatePipelineLayout();
    }

    /// <summary>Records the decals of one target: resolves its depth, then blends each decal over the colour.</summary>
    /// <param name="commandBuffer">The command buffer, outside any render pass, that the scene was recorded into.</param>
    /// <param name="target">The colour and depth the scene wrote, and the frame slot to use.</param>
    /// <param name="globalSet">The frame's global descriptor set, bound at set 0.</param>
    /// <param name="viewProjection">The camera's view times projection, in the row-vector convention the UBO uses.</param>
    /// <param name="decals">The decals to draw, in recording order.</param>
    public void Record(
        CommandBuffer commandBuffer,
        DecalTarget target,
        DescriptorSet globalSet,
        Matrix4x4 viewProjection,
        IReadOnlyList<DecalDraw> decals)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(target.Slot, slots.Length);
        // shortcut: a one-sample depth cannot be resolved, so decals are skipped without multisampling; read it directly to lift this.
        if (decals.Count == 0 || target.Samples == SampleCountFlags.Count1Bit)
        {
            return;
        }

        var count = Math.Min(decals.Count, Capacity);
        var slot = slots[target.Slot];
        slot.Prepare(target, depthLayout, depthPool);
        WriteBoxes(slot, decals, count);
        ResolveDepth(commandBuffer, slot, target, ResolvePass(target.DepthFormat, target.Samples));
        DrawDecals(commandBuffer, slot, target, globalSet, viewProjection, decals, count);
    }

    /// <summary>Forgets the framebuffers of earlier targets, whose views were destroyed; the device is idle.</summary>
    public void InvalidateTargets()
    {
        foreach (var slot in slots)
        {
            slot.InvalidateTargets();
        }
    }

    /// <summary>Destroys the pass's pipelines, render passes, layouts and per-slot resources.</summary>
    public void Dispose()
    {
        foreach (var pipeline in pipelines.Values)
        {
            pipeline.Dispose();
        }

        pipelines.Clear();
        foreach (var pass in colorPasses.Values)
        {
            vk.DestroyRenderPass(vulkan.Device.VkDevice, pass, null);
        }

        colorPasses.Clear();
        if (resolvePass.Handle != 0)
        {
            vk.DestroyRenderPass(vulkan.Device.VkDevice, resolvePass, null);
        }

        vk.DestroyPipelineLayout(vulkan.Device.VkDevice, pipelineLayout, null);
        depthPool.Dispose();
        depthLayout.Dispose();
        foreach (var slot in slots)
        {
            slot.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    // Writes the world-space corners of each decal's box, 36 vertices apiece, into the slot's vertex buffer.
    void WriteBoxes(DecalSlot slot, IReadOnlyList<DecalDraw> decals, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var world = decals[i].World;
            for (var v = 0; v < BoxVertices; v++)
            {
                corners[(i * BoxVertices) + v] = Vector3.Transform(DecalGeometry.Corner(v), world);
            }
        }

        corners.AsSpan(0, count * BoxVertices).CopyTo(slot.Vertices.AsSpan<Vector3>());
    }

    void ResolveDepth(CommandBuffer commandBuffer, DecalSlot slot, DecalTarget target, RenderPass resolve)
    {
        var framebuffer = slot.ResolveFramebuffer(resolve, target.DepthView, target.Extent);
        var begin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = resolve,
            Framebuffer = framebuffer,
            RenderArea = new Rect2D(new Offset2D(), target.Extent),
        };
        vk.CmdBeginRenderPass(commandBuffer, &begin, SubpassContents.Inline);
        vk.CmdEndRenderPass(commandBuffer);
    }

    void DrawDecals(
        CommandBuffer commandBuffer,
        DecalSlot slot,
        DecalTarget target,
        DescriptorSet globalSet,
        Matrix4x4 viewProjection,
        IReadOnlyList<DecalDraw> decals,
        int count)
    {
        var colorPass = ColorPass(target.ColorFormat, target.ColorLayout);
        var framebuffer = slot.ColorFramebuffer(colorPass, target.Color, target.Extent);
        var begin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = colorPass,
            Framebuffer = framebuffer,
            RenderArea = new Rect2D(new Offset2D(), target.Extent),
        };
        vk.CmdBeginRenderPass(commandBuffer, &begin, SubpassContents.Inline);

        var viewport = new Viewport
        {
            X = 0f,
            Y = 0f,
            Width = target.Extent.Width,
            Height = target.Extent.Height,
            MinDepth = 0f,
            MaxDepth = 1f,
        };
        var scissor = new Rect2D(new Offset2D(), target.Extent);
        vk.CmdSetViewport(commandBuffer, 0, 1, &viewport);
        vk.CmdSetScissor(commandBuffer, 0, 1, &scissor);

        var sets = stackalloc DescriptorSet[2] { globalSet, slot.DepthSet };
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, pipelineLayout, 0, 2, sets, 0, null);

        var inverseViewProjection = Matrix4x4.Identity;
        _ = Matrix4x4.Invert(viewProjection, out inverseViewProjection);
        var bound = default(StandardPipeline);
        for (var i = 0; i < count; i++)
        {
            var draw = decals[i];
            var pipeline = PipelineFor(draw.Material, colorPass);
            if (!ReferenceEquals(pipeline, bound))
            {
                pipeline.Bind(commandBuffer);
                bound = pipeline;
            }

            _ = Matrix4x4.Invert(draw.World, out var inverseWorld);
            var push = new DecalPush(viewProjection, Matrix4x4.Multiply(inverseViewProjection, inverseWorld));
            vk.CmdPushConstants(commandBuffer, pipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                0, PushSize, &push);

            var offset = (ulong)i * BoxVertices * (ulong)sizeof(Vector3);
            var vertexBuffer = slot.Vertices.VkBuffer;
            vk.CmdBindVertexBuffers(commandBuffer, 0, 1, &vertexBuffer, &offset);
            vk.CmdDraw(commandBuffer, BoxVertices, 1, 0, 0);
        }

        vk.CmdEndRenderPass(commandBuffer);
    }

    /// <summary>The 128-byte push block the decal shader reads: the view-projection, then the NDC-to-local matrix.</summary>
    readonly record struct DecalPush(Matrix4x4 ViewProjection, Matrix4x4 LocalFromNdc);
}
