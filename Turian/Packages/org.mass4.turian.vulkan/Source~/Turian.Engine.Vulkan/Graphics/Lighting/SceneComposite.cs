namespace Turian.Engine.Core;

/// <summary>Mixes the bloom into the HDR scene and tone maps it over the background colour as the first draw of the host's display pass.</summary>
sealed unsafe class SceneComposite : IDisposable
{
    readonly Vulkan vulkan;
    readonly Vk vk;
    readonly DescriptorSetLayout layout;
    readonly DescriptorPool pool;
    readonly PipelineLayout pipelineLayout;
    readonly DescriptorSet[] sets = new DescriptorSet[2];
    readonly Sampler sampler;
    StandardPipeline? pipeline;

    /// <summary>Creates the pass for the host's render pass.</summary>
    public SceneComposite(Vulkan vulkan, RenderPass hostPass, Sampler sampler)
    {
        this.sampler = sampler;
        this.vulkan = vulkan;
        vk = vulkan.Vk;
        layout = new DescriptorSetLayoutBuilder(vk, vulkan.Device)
            .AddBinding(0, DescriptorType.SampledImage, ShaderStageFlags.FragmentBit)
            .AddBinding(1, DescriptorType.SampledImage, ShaderStageFlags.FragmentBit)
            .AddBinding(2, DescriptorType.Sampler, ShaderStageFlags.FragmentBit)
            .Build();
        pool = new DescriptorPoolBuilder(vk, vulkan.Device)
            .SetMaxSets(2)
            .AddPoolSize(DescriptorType.SampledImage, 4)
            .AddPoolSize(DescriptorType.Sampler, 2)
            .Build();
        for (var i = 0; i < sets.Length; i++)
        {
            if (!pool.AllocateDescriptorSet(layout.GetDescriptorSetLayout(), ref sets[i]))
            {
                throw new VulkanException("Composite descriptor allocation failed.");
            }
        }

        var setLayout = layout.GetDescriptorSetLayout();
        var range = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Push));
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range,
        };
        if (vk.CreatePipelineLayout(vulkan.Device.VkDevice, &info, null, out pipelineLayout) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create the composite pipeline layout.");
        }

        SetHostPass(hostPass);
    }

    /// <summary>Rebuilds the pipeline for a new host render pass; the device is idle.</summary>
    public void SetHostPass(RenderPass hostPass)
    {
        pipeline?.Dispose();
        var config = new PipelineConfigInfo();
        StandardPipeline.DefaultPipelineConfigInfo(ref config);
        StandardPipeline.EnableMultiSampling(ref config, vulkan.Device.MsaaSamples);
        config.DepthStencilInfo.DepthTestEnable = Vk.False;
        config.DepthStencilInfo.DepthWriteEnable = Vk.False;
        config.BindingDescriptions = [];
        config.AttributeDescriptions = [];
        config.PipelineLayout = pipelineLayout;
        config.RenderPass = hostPass;
        pipeline = new StandardPipeline(vk, vulkan.Device, "composite.vert.spv", "composite.frag.spv", config);
    }

    /// <summary>Points the sets at the target's two images and the bloom, if any; the device is idle.</summary>
    public void SetTarget(HdrTarget target, ImageView? bloom)
    {
        for (var i = 0; i < sets.Length; i++)
        {
            var scene = target.Resolved(i).View;
            Write(sets[i], 0, DescriptorType.SampledImage, scene);
            Write(sets[i], 1, DescriptorType.SampledImage, bloom ?? scene);
            Write(sets[i], 2, DescriptorType.Sampler, default);
        }
    }

    void Write(DescriptorSet set, uint binding, DescriptorType type, ImageView view)
    {
        var image = new DescriptorImageInfo
        {
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
            ImageView = view,
            Sampler = sampler,
        };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = type,
            PImageInfo = &image,
        };
        vk.UpdateDescriptorSets(vulkan.Device.VkDevice, 1, &write, 0, null);
    }

    /// <summary>Draws the composite inside the host's render pass.</summary>
    public void Record(CommandBuffer commandBuffer, int image, Vector4 background, in QualitySettings quality)
    {
        pipeline!.Bind(commandBuffer);
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, pipelineLayout, 0, 1, in sets[image], 0,
            null);
        var push = new Push(background, quality.Exposure, (uint)quality.Tonemapper, quality.Bloom);
        vk.CmdPushConstants(commandBuffer, pipelineLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Push), &push);
        vk.CmdDraw(commandBuffer, 3, 1, 0, 0);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pipeline?.Dispose();
        vk.DestroyPipelineLayout(vulkan.Device.VkDevice, pipelineLayout, null);
        pool.Dispose();
        layout.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Push(Vector4 Background, float Exposure, uint Tonemapper, float Bloom);
}
