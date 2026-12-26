namespace Turian.Engine.Core;

/// <summary>A compute shader with its pipeline layout; entry point <c>main</c>.</summary>
sealed unsafe class ComputePipeline : IDisposable
{
    readonly Vulkan vulkan;
    readonly Vk vk;
    readonly Pipeline pipeline;

    /// <summary>The layout descriptor sets and push constants are bound with.</summary>
    public PipelineLayout Layout { get; }

    /// <summary>Builds the pipeline of an embedded shader.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="shaderFile">The embedded <c>.comp.spv</c> file name.</param>
    /// <param name="setLayouts">The descriptor set layouts, set 0 first.</param>
    /// <param name="pushConstantSize">The bytes of push constants, or zero.</param>
    public ComputePipeline(Vulkan vulkan, string shaderFile,
        ReadOnlySpan<Silk.NET.Vulkan.DescriptorSetLayout> setLayouts, uint pushConstantSize = 0)
        : this(vulkan, FileUtil.GetShaderBytes(shaderFile, nameof(ComputePipeline)), setLayouts, pushConstantSize)
    {
    }

    /// <summary>Builds the pipeline of SPIR-V already in memory.</summary>
    public ComputePipeline(Vulkan vulkan, byte[] spirv,
        ReadOnlySpan<Silk.NET.Vulkan.DescriptorSetLayout> setLayouts, uint pushConstantSize = 0)
    {
        this.vulkan = vulkan;
        vk = vulkan.Vk;
        var device = vulkan.Device.VkDevice;
        var range = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, pushConstantSize);
        fixed (Silk.NET.Vulkan.DescriptorSetLayout* sets = setLayouts)
        {
            var layoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)setLayouts.Length,
                PSetLayouts = sets,
                PushConstantRangeCount = pushConstantSize == 0 ? 0u : 1u,
                PPushConstantRanges = &range,
            };
            if (vk.CreatePipelineLayout(device, &layoutInfo, null, out var layout) != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create a compute pipeline layout.");
            }

            Layout = layout;
        }

        fixed (byte* code = spirv)
        {
            var moduleInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirv.Length,
                PCode = (uint*)code,
            };
            if (vk.CreateShaderModule(device, &moduleInfo, null, out var module) != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create a compute shader module.");
            }

            var name = SilkMarshal.StringToPtr("main");
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = Layout,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = (byte*)name,
                },
            };
            var result = vk.CreateComputePipelines(device, default, 1, &info, null, out pipeline);
            vk.DestroyShaderModule(device, module, null);
            _ = SilkMarshal.Free(name);
            if (result != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create a compute pipeline: {0}", result);
            }
        }
    }

    /// <summary>Binds the pipeline to the compute bind point.</summary>
    public void Bind(CommandBuffer commandBuffer) =>
        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Compute, pipeline);

    /// <summary>Binds one descriptor set at <paramref name="index"/>.</summary>
    public void BindSet(CommandBuffer commandBuffer, DescriptorSet set, uint index = 0) =>
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Compute, Layout, index, 1, in set, 0, null);

    /// <summary>Sets the push constants.</summary>
    public void Push<T>(CommandBuffer commandBuffer, in T constants)
        where T : unmanaged
    {
        var copy = constants;
        vk.CmdPushConstants(commandBuffer, Layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(T), &copy);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        vk.DestroyPipeline(vulkan.Device.VkDevice, pipeline, null);
        vk.DestroyPipelineLayout(vulkan.Device.VkDevice, Layout, null);
    }
}
