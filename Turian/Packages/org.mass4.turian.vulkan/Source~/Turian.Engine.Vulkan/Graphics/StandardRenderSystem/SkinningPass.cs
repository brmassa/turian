namespace Turian.Engine.Core;

/// <summary>
/// The compute pass that morphs and skins meshes once per frame into ordinary vertex buffers, so every graphics
/// pipeline draws them like any other model.
/// </summary>
sealed unsafe class SkinningPass : IDisposable
{
    const uint groupSize = 64;
    const uint pushWords = 10;

    // Marshal.OffsetOf reflects, so it runs once instead of every frame.
    static readonly uint positionWord = Word(nameof(Vertex.Position));
    static readonly uint normalWord = Word(nameof(Vertex.Normal));
    static readonly uint tangentWord = Word(nameof(Vertex.Tangent));

    readonly Vulkan vulkan;
    readonly RetiredResources retired;
    readonly DescriptorSetLayout layout;
    readonly PipelineLayout pipelineLayout;
    readonly Pipeline pipeline;
    // By reference: a copy of a scene, such as the running one, holds components with the same ids.
    readonly Dictionary<SkinnedModelComponent, SkinnedInstance> instances = new(ReferenceEqualityComparer.Instance);
    readonly List<SkinnedInstance> unseen = [];

    /// <summary>Builds the compute pipeline.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="retired">Where instances still read by frames in flight go.</param>
    public SkinningPass(Vulkan vulkan, RetiredResources retired)
    {
        this.vulkan = vulkan;
        this.retired = retired;
        var builder = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device);
        for (var binding = 0u; binding < 4; binding++)
        {
            builder.AddBinding(binding, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit);
        }

        layout = builder.Build();
        pipelineLayout = CreateLayout();
        pipeline = CreatePipeline();
    }

    /// <summary>The instances some view of the latest prepared frame may draw.</summary>
    public HashSet<SkinnedInstance> Visible { get; } = [];

    /// <summary>Forgets the previous frame's visible instances.</summary>
    public void BeginFrame() => Visible.Clear();

    /// <summary>Has <see cref="Record"/> pose an instance this frame.</summary>
    /// <param name="instance">An instance of this frame.</param>
    public void Show(SkinnedInstance instance) => Visible.Add(instance);

    /// <summary>Gets the instance bound to a component in this frame, or null when it is drawn static.</summary>
    /// <param name="component">The component drawn.</param>
    public SkinnedInstance? Current(ModelComponent component) =>
        component is SkinnedModelComponent skinned && instances.TryGetValue(skinned, out var instance)
        && instance.LastSeen == retired.Frame
            ? instance
            : null;

    /// <summary>Gets the component's instance, replaced when its model, mesh or joint count changed.</summary>
    /// <param name="component">A component that has bound its skin, or whose mesh has morph targets.</param>
    /// <param name="source">Its model, which must have a deform buffer.</param>
    /// <param name="morphs">The morph targets of the mesh drawn, or null.</param>
    public SkinnedInstance Get(SkinnedModelComponent component, VulkanModel source, MeshMorphs? morphs)
    {
        if (!instances.TryGetValue(component, out var instance) || !ReferenceEquals(instance.Source, source)
            || !ReferenceEquals(instance.Morphs, morphs)
            || instance.JointCount != (source.IsSkinned ? component.JointCount : 0))
        {
            retired.Retire(instance);
            instances[component] = instance = new SkinnedInstance(vulkan, layout, component, source, morphs);
        }

        instance.LastSeen = retired.Frame;
        return instance;
    }

    /// <summary>Releases the instances of components no longer drawn.</summary>
    public void ReleaseUnseen()
    {
        unseen.Clear();
        foreach (var instance in instances.Values)
        {
            if (retired.Frame - instance.LastSeen > SwapChain.MaxFramesInFlight)
            {
                unseen.Add(instance);
            }
        }

        foreach (var instance in unseen)
        {
            retired.Retire(instance);
            instances.Remove(instance.Component);
        }

        unseen.Clear();
    }

    /// <summary>Dispatches every visible instance; must be recorded outside a render pass.</summary>
    /// <param name="commandBuffer">The frame's command buffer.</param>
    /// <param name="frame">The frame slot.</param>
    /// <param name="keepsPrevious">Whether models that change their pose keep the vertices of the previous frame.</param>
    public void Record(CommandBuffer commandBuffer, int frame, bool keepsPrevious)
    {
        if (Visible.Count == 0)
        {
            return;
        }

        if (keepsPrevious)
        {
            Barrier(commandBuffer, PipelineStageFlags.VertexInputBit | PipelineStageFlags.ComputeShaderBit,
                PipelineStageFlags.TransferBit, AccessFlags.ShaderWriteBit,
                AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
            foreach (var instance in Visible)
            {
                instance.KeepPrevious(commandBuffer);
            }
        }

        // The previous frame and the copies may still be reading the vertices this one overwrites.
        Barrier(commandBuffer, PipelineStageFlags.VertexInputBit | PipelineStageFlags.TransferBit,
            PipelineStageFlags.ComputeShaderBit, 0, AccessFlags.ShaderWriteBit);
        vulkan.Vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Compute, pipeline);
        var push = stackalloc uint[]
        {
            0, 0, 0, Vertex.SizeOf() / sizeof(float),
            positionWord, normalWord, tangentWord, 0, 0, 0,
        };
        foreach (var instance in Visible)
        {
            var set = instance.Upload(frame);
            instance.Posed = (instance.LastSeen, instance.PoseVersion);
            vulkan.Vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Compute, pipelineLayout, 0, 1, in set,
                0, null);
            push[0] = instance.First;
            push[1] = instance.End - instance.First;
            push[2] = (uint)instance.JointCount;
            push[7] = instance.ActiveTargets;
            push[8] = instance.Morphs is null ? 0u : 1u;
            push[9] = instance.Source.MorphStart;
            vulkan.Vk.CmdPushConstants(commandBuffer, pipelineLayout, ShaderStageFlags.ComputeBit, 0,
                pushWords * sizeof(uint), push);
            vulkan.Vk.CmdDispatch(commandBuffer, (push[1] + groupSize - 1) / groupSize, 1, 1);
        }

        Barrier(commandBuffer, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
            PipelineStageFlags.VertexInputBit, AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
            AccessFlags.VertexAttributeReadBit);
    }

    /// <summary>Releases everything; the caller has waited for the device to go idle.</summary>
    public void Dispose()
    {
        foreach (var instance in instances.Values)
        {
            instance.Dispose();
        }

        instances.Clear();
        Visible.Clear();
        vulkan.Vk.DestroyPipeline(vulkan.Device.VkDevice, pipeline, null);
        vulkan.Vk.DestroyPipelineLayout(vulkan.Device.VkDevice, pipelineLayout, null);
        layout.Dispose();
    }

    static uint Word(string field) => (uint)Marshal.OffsetOf<Vertex>(field) / sizeof(float);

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

    PipelineLayout CreateLayout()
    {
        var set = layout.GetDescriptorSetLayout();
        PushConstantRange push = new(ShaderStageFlags.ComputeBit, 0, pushWords * sizeof(uint));
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &set,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push,
        };
        var result = vulkan.Vk.CreatePipelineLayout(vulkan.Device.VkDevice, in info, null, out var created);
        return result == Result.Success
            ? created
            : throw new VulkanException("Vulkan: failed to create skinning pipeline layout: {0}", result);
    }

    Pipeline CreatePipeline()
    {
        var code = FileUtil.GetShaderBytes("skinning.comp.spv", nameof(SkinningPass));
        ShaderModule shader;
        fixed (byte* bytes = code)
        {
            ShaderModuleCreateInfo module = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)code.Length,
                PCode = (uint*)bytes,
            };
            var loaded = vulkan.Vk.CreateShaderModule(vulkan.Device.VkDevice, in module, null, out shader);
            if (loaded != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create skinning shader: {0}", loaded);
            }
        }

        Pipeline created;
        Result result;
        fixed (byte* entry = "main\0"u8)
        {
            ComputePipelineCreateInfo info = new()
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = pipelineLayout,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = shader,
                    PName = entry,
                },
            };
            result = vulkan.Vk.CreateComputePipelines(vulkan.Device.VkDevice, default, 1, in info, null, out created);
        }

        vulkan.Vk.DestroyShaderModule(vulkan.Device.VkDevice, shader, null);
        return result == Result.Success
            ? created
            : throw new VulkanException("Vulkan: failed to create skinning pipeline: {0}", result);
    }
}
