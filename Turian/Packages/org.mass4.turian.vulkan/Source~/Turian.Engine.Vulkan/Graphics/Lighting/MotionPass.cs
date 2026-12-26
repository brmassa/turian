namespace Turian.Engine.Core;

/// <summary>
/// Draws how far each moving surface travelled on the screen since the previous frame, so that effects with a history
/// can follow it. Everything else follows the camera.
/// </summary>
sealed unsafe class MotionPass : IDisposable
{
    /// <summary>The format of the motion map.</summary>
    public const Format Format = Format.R16G16Sfloat;

    /// <summary>Fills the map where only the camera moved; the shaders take anything above 1000 for it.</summary>
    public const float Still = 10000f;

    readonly Vulkan vulkan;
    readonly DescriptorSetLayout depthLayout;
    readonly DescriptorPool pool;
    readonly DescriptorSet[] depthSets;
    readonly PipelineLayout layout;
    readonly StandardPipeline pipeline;
    readonly Vector2 sample;
    bool blank = true;

    /// <summary>Builds the pipeline.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="instanceLayout">The set layout of the scene's instance buffers.</param>
    /// <param name="slots">The frames in flight.</param>
    public MotionPass(Vulkan vulkan, DescriptorSetLayout instanceLayout, int slots)
    {
        this.vulkan = vulkan;
        sample = FirstSample(vulkan.Device.MsaaSamples);
        depthLayout = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device)
            .AddBinding(0, DescriptorType.SampledImage, ShaderStageFlags.FragmentBit).Build();
        pool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device).SetMaxSets((uint)slots)
            .AddPoolSize(DescriptorType.SampledImage, (uint)slots).Build();
        depthSets = new DescriptorSet[slots];
        for (var i = 0; i < slots; i++)
        {
            if (!pool.AllocateDescriptorSet(depthLayout.GetDescriptorSetLayout(), ref depthSets[i]))
            {
                throw new VulkanException("Motion descriptor allocation failed.");
            }
        }

        layout = CreateLayout(instanceLayout.GetDescriptorSetLayout());
        pipeline = CreatePipeline();
    }

    /// <summary>Points a slot's set at the depth to compare with; the GPU must be done with the slot.</summary>
    public void Prepare(int slot, GpuImage depth)
    {
        var info = new DescriptorImageInfo { ImageLayout = ImageLayout.ShaderReadOnlyOptimal, ImageView = depth.View };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = depthSets[slot],
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &info,
        };
        vulkan.Vk.UpdateDescriptorSets(vulkan.Device.VkDevice, 1, &write, 0, null);
    }

    /// <summary>Notes that the map was created anew, and holds <see cref="Still"/>.</summary>
    public void Reset() => blank = true;

    /// <summary>Draws the map after the prepass, unless nothing moved in this frame or the last.</summary>
    /// <returns>Whether it recorded anything.</returns>
    public bool Record(SceneFrame frame, GpuImage map)
    {
        var moving = frame.Standard.HasMotion;
        if (!moving && blank)
        {
            return false;
        }

        blank = !moving;
        var commandBuffer = frame.Info.CommandBuffer;
        map.Transition(commandBuffer, ImageLayout.ColorAttachmentOptimal, PipelineStageFlags2.ColorAttachmentOutputBit,
            AccessFlags2.ColorAttachmentWriteBit);
        Begin(commandBuffer, map);
        if (moving)
        {
            pipeline.Bind(commandBuffer);
            var set = depthSets[frame.Slot];
            vulkan.Vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, layout, 0, 1, in set, 0, null);
            var push = new MotionPush(frame.ViewProjection, frame.PreviousViewProjection
                * Matrix4x4.CreateTranslation(frame.Jitter.X, frame.Jitter.Y, 0f));
            vulkan.Vk.CmdPushConstants(commandBuffer, layout, ShaderStageFlags.VertexBit, 0,
                (uint)sizeof(MotionPush), &push);
            frame.Standard.RecordMotion(commandBuffer, frame.Slot, layout);
        }

        vulkan.Vk.CmdEndRendering(commandBuffer);
        map.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal, PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderSampledReadBit);
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pipeline.Dispose();
        vulkan.Vk.DestroyPipelineLayout(vulkan.Device.VkDevice, layout, null);
        pool.Dispose();
        depthLayout.Dispose();
    }

    void Begin(CommandBuffer commandBuffer, GpuImage map)
    {
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = map.View,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue(new ClearColorValue(Still, Still)),
        };
        var area = new Rect2D(default, map.Extent);
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = area,
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        vulkan.Vk.CmdBeginRendering(commandBuffer, &info);
        // The depth is the first sample's, so the pixel centres move onto it: the same surfaces are hit, edges too.
        var viewport = new Viewport(0.5f - sample.X, 0.5f - sample.Y, map.Extent.Width, map.Extent.Height, 0f, 1f);
        vulkan.Vk.CmdSetViewport(commandBuffer, 0, 1, &viewport);
        vulkan.Vk.CmdSetScissor(commandBuffer, 0, 1, &area);
    }

    // The standard sample locations of the Vulkan specification.
    static Vector2 FirstSample(SampleCountFlags samples) => samples switch
    {
        SampleCountFlags.Count2Bit => new Vector2(0.75f, 0.75f),
        SampleCountFlags.Count4Bit => new Vector2(0.375f, 0.125f),
        SampleCountFlags.Count8Bit => new Vector2(0.5625f, 0.3125f),
        SampleCountFlags.Count16Bit => new Vector2(0.5625f, 0.5625f),
        _ => new Vector2(0.5f, 0.5f),
    };

    PipelineLayout CreateLayout(Silk.NET.Vulkan.DescriptorSetLayout instances)
    {
        var sets = stackalloc[] { depthLayout.GetDescriptorSetLayout(), instances, instances };
        var range = new PushConstantRange(ShaderStageFlags.VertexBit, 0, (uint)sizeof(MotionPush));
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 3,
            PSetLayouts = sets,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range,
        };
        return vulkan.Vk.CreatePipelineLayout(vulkan.Device.VkDevice, &info, null, out var created) == Result.Success
            ? created
            : throw new VulkanException("Vulkan: failed to create the motion pipeline layout.");
    }

    StandardPipeline CreatePipeline()
    {
        var config = new PipelineConfigInfo();
        StandardPipeline.DefaultPipelineConfigInfo(ref config);
        config.DepthStencilInfo.DepthTestEnable = Vk.False;
        config.DepthStencilInfo.DepthWriteEnable = Vk.False;
        config.ColorFormat = Format;
        config.PipelineLayout = layout;
        var offset = (uint)Marshal.OffsetOf<Vertex>(nameof(Vertex.Position));
        config.BindingDescriptions =
        [
            new VertexInputBindingDescription(0, Vertex.SizeOf(), VertexInputRate.Vertex),
            new VertexInputBindingDescription(1, Vertex.SizeOf(), VertexInputRate.Vertex),
        ];
        config.AttributeDescriptions =
        [
            new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, offset),
            new VertexInputAttributeDescription(1, 1, Format.R32G32B32Sfloat, offset),
        ];
        return new StandardPipeline(vulkan.Vk, vulkan.Device, "motion.vert.spv", "motion.frag.spv", config,
            nameof(MotionPass));
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct MotionPush(Matrix4x4 ViewProjection, Matrix4x4 PreviousViewProjection);
}
