namespace Turian.Engine.Core;

sealed unsafe partial class DecalPass
{
    PipelineLayout CreatePipelineLayout()
    {
        var setLayouts = stackalloc Silk.NET.Vulkan.DescriptorSetLayout[2]
        {
            globalLayout,
            depthLayout.GetDescriptorSetLayout(),
        };
        var range = new PushConstantRange
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = PushSize,
        };
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 2,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range,
        };
        if (vk.CreatePipelineLayout(vulkan.Device.VkDevice, &info, null, out var layout) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create the decal pipeline layout.");
        }

        return layout;
    }

    // Blends decals over the colour, which the pass loads, so the scene under them is kept.
    RenderPass ColorPass(Format format, ImageLayout layout)
    {
        if (colorPasses.TryGetValue((format, layout), out var existing))
        {
            return existing;
        }

        var colorAttachment = new AttachmentDescription
        {
            Format = format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = layout,
            FinalLayout = layout,
        };
        var colorRef = new AttachmentReference { Attachment = 0, Layout = ImageLayout.ColorAttachmentOptimal };
        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
        };

        // The scene's colour writes must finish before decals blend over them; the resolved depth is read after its write.
        var dependencies = stackalloc SubpassDependency[2]
        {
            new()
            {
                SrcSubpass = Vk.SubpassExternal,
                DstSubpass = 0,
                SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
                DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
            },
            new()
            {
                SrcSubpass = Vk.SubpassExternal,
                DstSubpass = 0,
                SrcStageMask = PipelineStageFlags.LateFragmentTestsBit,
                SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
                DstStageMask = PipelineStageFlags.FragmentShaderBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
            },
        };
        var pass = CreatePass([colorAttachment], subpass, dependencies, 2);
        colorPasses[(format, layout)] = pass;
        return pass;
    }

    // Resolves the scene's multisampled depth into a one-sample image with the device's depth resolve mode.
    RenderPass ResolvePass(Format format, SampleCountFlags samples)
    {
        if (resolvePass.Handle != 0 && resolveFormat == format && resolveSamples == samples)
        {
            return resolvePass;
        }

        if (resolvePass.Handle != 0)
        {
            vk.DestroyRenderPass(vulkan.Device.VkDevice, resolvePass, null);
        }

        // Depth resolve is a Vulkan 1.2 subpass feature, so the pass uses the RenderPass2 path that carries it.
        var attachments = stackalloc AttachmentDescription2[2]
        {
            new()
            {
                SType = StructureType.AttachmentDescription2,
                Format = format,
                Samples = samples,
                LoadOp = AttachmentLoadOp.Load,
                // The display pass tests against this depth after the decals.
                StoreOp = AttachmentStoreOp.Store,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
                FinalLayout = ImageLayout.DepthStencilAttachmentOptimal,
            },
            new()
            {
                SType = StructureType.AttachmentDescription2,
                Format = format,
                Samples = SampleCountFlags.Count1Bit,
                LoadOp = AttachmentLoadOp.DontCare,
                StoreOp = AttachmentStoreOp.Store,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined,
                FinalLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            },
        };
        var depthRef = new AttachmentReference2
        {
            SType = StructureType.AttachmentReference2,
            Attachment = 0,
            Layout = ImageLayout.DepthStencilAttachmentOptimal,
            AspectMask = ImageAspectFlags.DepthBit,
        };
        var resolveRef = new AttachmentReference2
        {
            SType = StructureType.AttachmentReference2,
            Attachment = 1,
            Layout = ImageLayout.DepthStencilAttachmentOptimal,
            AspectMask = ImageAspectFlags.DepthBit,
        };
        var resolveInfo = new SubpassDescriptionDepthStencilResolve
        {
            SType = StructureType.SubpassDescriptionDepthStencilResolve,
            DepthResolveMode = DepthResolveMode(),
            StencilResolveMode = ResolveModeFlags.None,
            PDepthStencilResolveAttachment = &resolveRef,
        };
        var subpass = new SubpassDescription2
        {
            SType = StructureType.SubpassDescription2,
            PipelineBindPoint = PipelineBindPoint.Graphics,
            PDepthStencilAttachment = &depthRef,
            PNext = &resolveInfo,
        };
        var dependency = new SubpassDependency2
        {
            SType = StructureType.SubpassDependency2,
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit
                           | PipelineStageFlags.ColorAttachmentOutputBit,
            DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit
                            | AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
        };
        var info = new RenderPassCreateInfo2
        {
            SType = StructureType.RenderPassCreateInfo2,
            AttachmentCount = 2,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dependency,
        };
        if (vk.CreateRenderPass2(vulkan.Device.VkDevice, &info, null, out resolvePass) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create the decal depth resolve pass.");
        }

        resolveFormat = format;
        resolveSamples = samples;
        return resolvePass;
    }

    RenderPass CreatePass(AttachmentDescription[] attachments, SubpassDescription subpass,
        SubpassDependency* dependencies, uint dependencyCount)
    {
        fixed (AttachmentDescription* attachmentsPtr = attachments)
        {
            var info = new RenderPassCreateInfo
            {
                SType = StructureType.RenderPassCreateInfo,
                AttachmentCount = (uint)attachments.Length,
                PAttachments = attachmentsPtr,
                SubpassCount = 1,
                PSubpasses = &subpass,
                DependencyCount = dependencyCount,
                PDependencies = dependencies,
            };
            if (vk.CreateRenderPass(vulkan.Device.VkDevice, &info, null, out var pass) != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create a decal render pass.");
            }

            return pass;
        }
    }

    // Prefers sample zero, which the renderer's depth reads already assume, then the min and max modes.
    ResolveModeFlags DepthResolveMode()
    {
        var resolveProperties = new PhysicalDeviceVulkan12Properties
        {
            SType = StructureType.PhysicalDeviceVulkan12Properties,
        };
        var properties = new PhysicalDeviceProperties2
        {
            SType = StructureType.PhysicalDeviceProperties2,
            PNext = &resolveProperties,
        };
        vk.GetPhysicalDeviceProperties2(vulkan.Device.VkPhysicalDevice, &properties);
        var supported = resolveProperties.SupportedDepthResolveModes;
        foreach (var mode in new[] { ResolveModeFlags.SampleZeroBit, ResolveModeFlags.MinBit, ResolveModeFlags.MaxBit })
        {
            if ((supported & mode) != 0)
            {
                return mode;
            }
        }

        throw new NotSupportedException("The device has no depth resolve mode, so decals cannot read the scene depth.");
    }

    StandardPipeline PipelineFor(MaterialResource material, RenderPass colorPass)
    {
        var key = (material, colorPass.Handle);
        if (pipelines.TryGetValue(key, out var pipeline))
        {
            return pipeline;
        }

        var program = material.DecalProgram
            ?? throw new InvalidOperationException("The decal material has no decal program.");
        var config = new PipelineConfigInfo();
        StandardPipeline.DefaultPipelineConfigInfo(ref config);
        config.BindingDescriptions =
        [
            new VertexInputBindingDescription { Binding = 0, Stride = (uint)sizeof(Vector3), InputRate = VertexInputRate.Vertex },
        ];
        config.AttributeDescriptions =
        [
            new VertexInputAttributeDescription { Location = 0, Binding = 0, Format = Format.R32G32B32Sfloat, Offset = 0 },
        ];
        StandardPipeline.EnableAlphaBlending(ref config);
        config.RasterizationInfo.CullMode = CullModeFlags.FrontBit;
        config.DepthStencilInfo.DepthTestEnable = Vk.False;
        config.DepthStencilInfo.DepthWriteEnable = Vk.False;
        config.PipelineLayout = pipelineLayout;
        config.RenderPass = colorPass;
        config.Subpass = 0;
        pipeline = new StandardPipeline(vk, vulkan.Device, program.Vertex, program.Fragment, config);
        pipelines[key] = pipeline;
        return pipeline;
    }
}
