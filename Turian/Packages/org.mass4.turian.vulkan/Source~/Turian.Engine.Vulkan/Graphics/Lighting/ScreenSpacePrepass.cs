namespace Turian.Engine.Core;

/// <summary>
/// Draws the camera's depth into the host's depth attachment with the device's samples, so the main pass shades each
/// pixel once, and hands the screen-space effects single-sample copies of that depth and of the normals.
/// </summary>
sealed unsafe class ScreenSpacePrepass(Vulkan vulkan, Buffer[] uniforms) : IDisposable
{
    const PipelineStageFlags2 depthStages =
        PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit;
    const AccessFlags2 depthAccess =
        AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.DepthStencilAttachmentWriteBit;

    readonly ScreenSpaceStage? resolve = vulkan.Device.MsaaSamples == SampleCountFlags.Count1Bit
        ? null
        : new ScreenSpaceStage(vulkan, "screenSpaceResolve.comp.spv", uniforms, 0, DescriptorType.SampledImage,
            DescriptorType.StorageImage);
    GpuImage? normals;

    /// <summary>Sizes the attachment and points the slot's resolve at this frame's images.</summary>
    public void Prepare(SceneFrame frame, ScreenSpaceImages? effects)
    {
        var extent = frame.Hdr.Extent;
        if (normals is null || normals.Extent.Width != extent.Width || normals.Extent.Height != extent.Height)
        {
            _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
            normals?.Dispose();
            normals = new GpuImage(vulkan, extent, ScenePasses.NormalRoughnessFormat, ImageUsageFlags.ColorAttachmentBit
                | (resolve is null ? ImageUsageFlags.TransferSrcBit : ImageUsageFlags.SampledBit),
                samples: vulkan.Device.MsaaSamples);
        }

        if (effects is not null)
        {
            resolve?.Write(frame.Slot,
            [
                new DescriptorImageInfo { ImageLayout = ImageLayout.ShaderReadOnlyOptimal, ImageView = normals.View },
                new DescriptorImageInfo { ImageLayout = ImageLayout.General, ImageView = effects.Normals.View },
            ]);
        }
    }

    /// <summary>Records the prepass; the host's depth is left in the depth attachment layout.</summary>
    public void Record(SceneFrame frame, ScreenSpaceImages? effects, Image depthImage, ImageView depthView)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        // A resolve reads its source and writes its target in the colour output stage, also for depth.
        const PipelineStageFlags2 attachmentStages = depthStages | PipelineStageFlags2.ColorAttachmentOutputBit;
        DepthBarrier(vulkan, commandBuffer, depthImage,
            (ImageLayout.Undefined, depthStages, AccessFlags2.DepthStencilAttachmentWriteBit),
            (ImageLayout.DepthStencilAttachmentOptimal, attachmentStages,
                depthAccess | AccessFlags2.ColorAttachmentReadBit));
        normals!.Transition(commandBuffer, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        var resolveDepth = effects is not null && resolve is not null;
        if (resolveDepth)
        {
            effects!.Depth.Transition(commandBuffer, ImageLayout.DepthStencilAttachmentOptimal,
                PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        }

        Draw(frame, depthView, resolveDepth ? effects!.Depth.View : default);
        if (effects is not null)
        {
            if (resolve is null)
            {
                Copy(commandBuffer, effects, depthImage);
            }
            else
            {
                Read(commandBuffer, normals);
                effects.Normals.Transition(commandBuffer, ImageLayout.General, PipelineStageFlags2.ComputeShaderBit,
                    AccessFlags2.ShaderStorageWriteBit);
                resolve.Dispatch(commandBuffer, frame.Slot, effects.Normals.Extent);
            }

            Read(commandBuffer, effects.Normals);
            Read(commandBuffer, effects.Depth);
        }

        // The main pass tests and writes the same depth.
        DepthBarrier(vulkan, commandBuffer, depthImage,
            (ImageLayout.DepthStencilAttachmentOptimal, attachmentStages | PipelineStageFlags2.CopyBit,
                AccessFlags2.DepthStencilAttachmentWriteBit),
            (ImageLayout.DepthStencilAttachmentOptimal, depthStages, depthAccess));
    }

    /// <summary>Readies the host's depth for a pass that clears it, when no prepass ran.</summary>
    public static void DiscardDepth(Vulkan vulkan, CommandBuffer commandBuffer, Image depthImage) =>
        DepthBarrier(vulkan, commandBuffer, depthImage,
            (ImageLayout.Undefined, depthStages, AccessFlags2.DepthStencilAttachmentWriteBit),
            (ImageLayout.DepthStencilAttachmentOptimal, depthStages, depthAccess));

    /// <inheritdoc />
    public void Dispose()
    {
        normals?.Dispose();
        resolve?.Dispose();
    }

    void Draw(SceneFrame frame, ImageView depthView, ImageView resolvedDepth)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = normals!.View,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
        };
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = depthView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            ResolveMode = resolvedDepth.Handle == 0 ? ResolveModeFlags.None : ResolveModeFlags.SampleZeroBit,
            ResolveImageView = resolvedDepth,
            ResolveImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1f, 0) },
        };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, normals.Extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
            PDepthAttachment = &depth,
        };
        vulkan.Vk.CmdBeginRendering(commandBuffer, &info);
        DynamicRendering.SetViewport(vulkan.Vk, commandBuffer, info.RenderArea);
        // The host's global set, not a copy: the main pass must compute the very same positions.
        frame.Standard.RecordPrepass(commandBuffer, frame.Slot, frame.Info.GlobalDescriptorSet);
        vulkan.Vk.CmdEndRendering(commandBuffer);
    }

    // One sample needs no resolve, but the host's depth cannot be sampled, so the effects get copies.
    void Copy(CommandBuffer commandBuffer, ScreenSpaceImages effects, Image depthImage)
    {
        normals!.Transition(commandBuffer, ImageLayout.TransferSrcOptimal, PipelineStageFlags2.CopyBit,
            AccessFlags2.TransferReadBit);
        effects.Normals.Transition(commandBuffer, ImageLayout.TransferDstOptimal, PipelineStageFlags2.CopyBit,
            AccessFlags2.TransferWriteBit);
        effects.Depth.Transition(commandBuffer, ImageLayout.TransferDstOptimal, PipelineStageFlags2.CopyBit,
            AccessFlags2.TransferWriteBit);
        DepthBarrier(vulkan, commandBuffer, depthImage,
            (ImageLayout.DepthStencilAttachmentOptimal, depthStages, AccessFlags2.DepthStencilAttachmentWriteBit),
            (ImageLayout.TransferSrcOptimal, PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit));
        CopyImage(commandBuffer, normals.Image, effects.Normals.Image, ImageAspectFlags.ColorBit, normals.Extent);
        CopyImage(commandBuffer, depthImage, effects.Depth.Image, ImageAspectFlags.DepthBit, normals.Extent);
        DepthBarrier(vulkan, commandBuffer, depthImage,
            (ImageLayout.TransferSrcOptimal, PipelineStageFlags2.CopyBit, AccessFlags2.None),
            (ImageLayout.DepthStencilAttachmentOptimal, depthStages, depthAccess));
    }

    void CopyImage(CommandBuffer commandBuffer, Image source, Image target, ImageAspectFlags aspect, Extent2D extent)
    {
        var layers = new ImageSubresourceLayers(aspect, 0, 0, 1);
        var region = new ImageCopy
        {
            SrcSubresource = layers,
            DstSubresource = layers,
            Extent = new Extent3D(extent.Width, extent.Height, 1),
        };
        vulkan.Vk.CmdCopyImage(commandBuffer, source, ImageLayout.TransferSrcOptimal, target,
            ImageLayout.TransferDstOptimal, 1, in region);
    }

    static void Read(CommandBuffer commandBuffer, GpuImage image) =>
        image.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.FragmentShaderBit,
            AccessFlags2.ShaderSampledReadBit);

    // Barriers on a combined depth-stencil image cover both aspects.
    static void DepthBarrier(Vulkan vulkan, CommandBuffer commandBuffer, Image image,
        (ImageLayout Layout, PipelineStageFlags2 Stage, AccessFlags2 Access) from,
        (ImageLayout Layout, PipelineStageFlags2 Stage, AccessFlags2 Access) to) =>
        GpuImage.Barrier(vulkan.Vk, commandBuffer, image,
            vulkan.Device.FindDepthFormat() is Format.D32Sfloat
                ? ImageAspectFlags.DepthBit
                : ImageAspectFlags.DepthBit | ImageAspectFlags.StencilBit,
            from, to);
}
