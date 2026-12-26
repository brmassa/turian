namespace Turian.Engine.Core;

/// <summary>Draws the environment behind the scene, in the main pass and in probe captures.</summary>
sealed unsafe class EnvironmentSky : IDisposable
{
    // The vertex stage declares the block too, since both stages come from one source.
    const ShaderStageFlags Stages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    readonly Vulkan vulkan;
    readonly Vk vk;
    readonly ProbeDescriptors sets;
    readonly DescriptorSet set;
    readonly PipelineLayout layout;
    readonly StandardPipeline scene;
    readonly StandardPipeline capture;

    /// <summary>Builds the two pipelines; call <see cref="SetSource"/> before drawing.</summary>
    public EnvironmentSky(Vulkan vulkan, Sampler sampler)
    {
        this.vulkan = vulkan;
        vk = vulkan.Vk;
        sets = new ProbeDescriptors(vulkan, 1, ShaderStageFlags.FragmentBit,
            DescriptorType.SampledImage, DescriptorType.Sampler);
        set = sets.Allocate();
        sets.Sampler(set, 1, sampler);
        var range = new PushConstantRange(Stages, 0, (uint)sizeof(Push));
        var setLayout = sets.Layout;
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range,
        };
        if (vk.CreatePipelineLayout(vulkan.Device.VkDevice, &info, null, out layout) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create the sky pipeline layout.");
        }

        scene = Build(ScenePass.Scene);
        capture = Build(ScenePass.Capture);
    }

    /// <summary>Points the sky at a cube; the device is idle.</summary>
    public void SetSource(ImageView cube) => sets.Image(set, 0, cube);

    /// <summary>Draws a view's sky where nothing nearer was drawn, inside a pass of <paramref name="pass"/>.</summary>
    public void Record(CommandBuffer commandBuffer, ScenePass pass, in Matrix4x4 viewProjection, float intensity)
    {
        _ = Matrix4x4.Invert(viewProjection, out var inverse);
        (pass == ScenePass.Scene ? scene : capture).Bind(commandBuffer);
        var bound = set;
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, layout, 0, 1, in bound, 0, null);
        var push = new Push(inverse, intensity);
        vk.CmdPushConstants(commandBuffer, layout, Stages, 0, (uint)sizeof(Push), &push);
        vk.CmdDraw(commandBuffer, 3, 1, 0, 0);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        scene.Dispose();
        capture.Dispose();
        vk.DestroyPipelineLayout(vulkan.Device.VkDevice, layout, null);
        sets.Dispose();
    }

    StandardPipeline Build(ScenePass pass)
    {
        var config = new PipelineConfigInfo();
        StandardPipeline.DefaultPipelineConfigInfo(ref config);
        StandardPipeline.EnableMultiSampling(ref config, ScenePasses.Samples(pass, vulkan.Device));
        config.DepthStencilInfo.DepthWriteEnable = Vk.False;
        config.DepthStencilInfo.DepthCompareOp = CompareOp.LessOrEqual;
        config.BindingDescriptions = [];
        config.AttributeDescriptions = [];
        config.ColorFormat = ScenePasses.Color(pass);
        config.DepthFormat = ScenePasses.Depth(pass, vulkan.Device);
        config.PipelineLayout = layout;
        return new StandardPipeline(vk, vulkan.Device, "sky.vert.spv", "sky.frag.spv", config);
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Push(Matrix4x4 InverseViewProjection, float Intensity);
}
