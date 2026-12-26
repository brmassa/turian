namespace Turian.Engine.Core;

/// <summary>
/// One compute step of the screen-space effects: its pipeline and descriptor sets, with the frame's uniforms, if it
/// reads any, at binding 0 and the images and sampler at the bindings after it.
/// </summary>
sealed unsafe class ScreenSpaceStage : IDisposable
{
    readonly Vulkan vulkan;
    readonly DescriptorType[] types;
    readonly DescriptorSetLayout layout;
    readonly DescriptorPool pool;
    readonly ComputePipeline pipeline;
    readonly DescriptorSet[] sets;

    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="shaderFile">The embedded compute shader.</param>
    /// <param name="uniforms">The uniform buffer of each frame slot.</param>
    /// <param name="pushSize">The bytes of push constants.</param>
    /// <param name="types">The descriptor types of bindings 1 onwards.</param>
    public ScreenSpaceStage(Vulkan vulkan, string shaderFile, Buffer[] uniforms, uint pushSize,
        params DescriptorType[] types)
        : this(vulkan, shaderFile, uniforms.Length, pushSize, types)
    {
        for (var i = 0; i < sets.Length; i++)
        {
            var buffer = uniforms[i].DescriptorInfo();
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = sets[i],
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &buffer,
            };
            vulkan.Vk.UpdateDescriptorSets(vulkan.Device.VkDevice, 1, &write, 0, null);
        }
    }

    /// <summary>Creates a stage without uniforms, whose sets the caller hands out.</summary>
    public ScreenSpaceStage(Vulkan vulkan, string shaderFile, int setCount, uint pushSize,
        params DescriptorType[] types)
    {
        this.vulkan = vulkan;
        this.types = types;
        var builder = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device)
            .AddBinding(0, DescriptorType.UniformBuffer, ShaderStageFlags.ComputeBit);
        for (var i = 0; i < types.Length; i++)
        {
            _ = builder.AddBinding((uint)i + 1, types[i], ShaderStageFlags.ComputeBit);
        }

        layout = builder.Build();
        var poolBuilder = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device)
            .SetMaxSets((uint)setCount)
            .AddPoolSize(DescriptorType.UniformBuffer, (uint)setCount);
        foreach (var type in types)
        {
            _ = poolBuilder.AddPoolSize(type, (uint)setCount);
        }

        pool = poolBuilder.Build();
        sets = new DescriptorSet[setCount];
        for (var i = 0; i < sets.Length; i++)
        {
            if (!pool.AllocateDescriptorSet(layout.GetDescriptorSetLayout(), ref sets[i]))
            {
                throw new VulkanException("Screen-space descriptor allocation failed.");
            }
        }

        pipeline = new ComputePipeline(vulkan, shaderFile, [layout.GetDescriptorSetLayout()], pushSize);
    }

    /// <summary>Writes a set's images, in binding order; the GPU must be done with the set.</summary>
    public void Write(int set, ReadOnlySpan<DescriptorImageInfo> images)
    {
        var writes = stackalloc WriteDescriptorSet[images.Length];
        fixed (DescriptorImageInfo* infos = images)
        {
            for (var i = 0; i < images.Length; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = sets[set],
                    DstBinding = (uint)i + 1,
                    DescriptorCount = 1,
                    DescriptorType = types[i],
                    PImageInfo = infos + i,
                };
            }

            vulkan.Vk.UpdateDescriptorSets(vulkan.Device.VkDevice, (uint)images.Length, writes, 0, null);
        }
    }

    /// <summary>Binds the stage and runs it over every pixel of an image of <paramref name="size"/>.</summary>
    public void Dispatch(CommandBuffer commandBuffer, int set, Extent2D size)
    {
        pipeline.Bind(commandBuffer);
        pipeline.BindSet(commandBuffer, sets[set]);
        vulkan.Vk.CmdDispatch(commandBuffer, (size.Width + 7) / 8, (size.Height + 7) / 8, 1);
    }

    /// <summary>Sets the push constants of the next dispatch.</summary>
    public void Push<T>(CommandBuffer commandBuffer, in T constants)
        where T : unmanaged => pipeline.Push(commandBuffer, constants);

    /// <inheritdoc />
    public void Dispose()
    {
        pipeline.Dispose();
        pool.Dispose();
        layout.Dispose();
    }
}
