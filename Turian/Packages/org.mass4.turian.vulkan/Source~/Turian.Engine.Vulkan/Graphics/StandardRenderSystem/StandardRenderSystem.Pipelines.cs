namespace Turian.Engine.Core;

/// <summary>Graphics pipelines of the standard render system, one per pass, surface program and blending.</summary>
public partial class StandardRenderSystem
{
    /// <summary>Gets the pipeline a material draws with in a pass, built once.</summary>
    StandardPipeline PipelineFor(MaterialResource material, ScenePass pass = ScenePass.Scene)
    {
        var lit = pass is ScenePass.Scene or ScenePass.SceneAfterPrepass or ScenePass.Capture;
        var key = (pass, material.SurfaceKey, pass == ScenePass.Shadow && material.Masked, lit && material.Blended);
        if (!pipelines.TryGetValue(key, out var pipeline))
        {
            pipelines[key] = pipeline = Build(pass, material.SurfaceProgram, key.Item3, key.Item4);
        }

        return pipeline;
    }

    unsafe void CreatePipelineLayout(
        Silk.NET.Vulkan.DescriptorSetLayout globalSetLayout, Silk.NET.Vulkan.DescriptorSetLayout lightingSetLayout)
    {
        var descriptorSetLayouts = stackalloc Silk.NET.Vulkan.DescriptorSetLayout[4]
        {
            globalSetLayout,
            materials.SetLayout.GetDescriptorSetLayout(),
            instanceLayout.GetDescriptorSetLayout(),
            lightingSetLayout,
        };
        PipelineLayoutCreateInfo pipelineLayoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 4,
            PSetLayouts = descriptorSetLayouts,
        };

        var result = vulkan.Vk.CreatePipelineLayout(vulkan.Device.VkDevice, in pipelineLayoutInfo, null,
            out pipelineLayout);
        if (result != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create pipeline layout: {0}", result);
        }
    }

    // Fills the config and builds the pipeline in one scope: the color blend state points at the config it was filled in.
    StandardPipeline Build(ScenePass pass, SurfaceProgram? program, bool masked, bool blended)
    {
        var config = new PipelineConfigInfo();
        StandardPipeline.DefaultPipelineConfigInfo(ref config);
        StandardPipeline.EnableMultiSampling(ref config, ScenePasses.Samples(pass, vulkan.Device));
        if (blended)
        {
            StandardPipeline.EnableTransparency(ref config);
        }

        else if (pass == ScenePass.SceneAfterPrepass)
        {
            config.DepthStencilInfo.DepthCompareOp = CompareOp.LessOrEqual;
            // Without depth writes the hardware rejects hidden fragments before shading, even of shaders that discard.
            config.DepthStencilInfo.DepthWriteEnable = Vk.False;
        }

        config.RasterizationInfo.DepthClampEnable =
            pass == ScenePass.Shadow && vulkan.Device.SupportsDepthClamp ? Vk.True : Vk.False;
        config.ColorFormat = ScenePasses.Color(pass);
        config.DepthFormat = ScenePasses.Depth(pass, vulkan.Device);
        config.PipelineLayout = pipelineLayout;

        // A program without its own vertex stage keeps the standard one, so its vertex inputs match the mesh.
        // Invariant: the main pass tests against the prepass's depth, so both pipelines must compute it identically.
        var vertex = WithInvariantPosition(program?.Vertex ?? Shader("standardShader.vert.spv"));
        var fragment = pass switch
        {
            ScenePass.Prepass => program?.Depth ?? Shader("prepass.frag.spv"),
            ScenePass.Shadow => masked ? program?.Depth ?? Shader("shadowMask.frag.spv") : null,
            _ => program?.Fragment ?? Shader("standardShader.frag.spv"),
        };
        return new StandardPipeline(vulkan.Vk, vulkan.Device, vertex, fragment, config);
    }

    // Slang drops the decoration, so it goes into the SPIR-V: right after the one that names the position.
    static byte[] WithInvariantPosition(byte[] spirv)
    {
        const uint decorate = 71, memberDecorate = 72, builtIn = 11, position = 0, invariant = 18;
        var words = MemoryMarshal.Cast<byte, uint>(spirv);
        for (var i = 5; i < words.Length;)
        {
            var opcode = words[i] & 0xFFFF;
            var length = (int)(words[i] >> 16);
            var member = opcode == memberDecorate ? 1 : 0;
            if (opcode is decorate or memberDecorate && length == 4 + member && words[i + 2 + member] == builtIn
                && words[i + 3 + member] == position)
            {
                uint[] added = member == 0
                    ? [(3u << 16) | decorate, words[i + 1], invariant]
                    : [(4u << 16) | memberDecorate, words[i + 1], words[i + 2], invariant];
                var at = (i + length) * sizeof(uint);
                return
                [
                    .. spirv.AsSpan(0, at), .. MemoryMarshal.AsBytes(added), .. spirv.AsSpan(at),
                ];
            }

            if (length == 0)
            {
                break;
            }

            i += length;
        }

        return spirv;
    }

    static byte[] Shader(string file) => FileUtil.GetShaderBytes(file, nameof(StandardRenderSystem));
}
