namespace Turian.Engine.Core;

public unsafe partial class OffscreenFrameTarget
{
    static int blitWarned;

    // The size the caller asked for; 0 means "same as the render size". Kept across Resize so it is re-clamped.
    uint requestedOutputWidth;
    uint requestedOutputHeight;

    Image outputImage;
    DeviceMemory outputMemory;
    ulong outputAllocationBytes;

    /// <summary>Gets the readback width in pixels: the render width unless a smaller output size is active.</summary>
    public uint OutputWidth { get; private set; }

    /// <summary>Gets the readback height in pixels: the render height unless a smaller output size is active.</summary>
    public uint OutputHeight { get; private set; }

    bool HasOutputImage => outputImage.Handle != 0;

    /// <summary>
    /// Sets the size the frame is read back at. The finished frame is linearly blitted to it on the GPU; render
    /// targets are untouched. Each side is clamped to the render size, and 0 or the render size reads back unscaled.
    /// </summary>
    /// <param name="width">The output width in pixels, or 0 for the render width.</param>
    /// <param name="height">The output height in pixels, or 0 for the render height.</param>
    public void SetOutputSize(uint width, uint height)
    {
        requestedOutputWidth = width;
        requestedOutputHeight = height;
        if (renderPass.Handle == 0)
        {
            return;
        }

        var (w, h) = ResolveOutputSize();
        if (w == OutputWidth && h == OutputHeight)
        {
            return;
        }

        _ = vk.DeviceWaitIdle(device.VkDevice);
        DestroyOutputImage();
        DestroyStagingBuffer();
        ApplyOutputSize();
        CreateOutputImage();
        CreateStagingBuffer();
    }

    (uint Width, uint Height) ResolveOutputSize()
    {
        var w = requestedOutputWidth == 0 ? Width : Math.Min(requestedOutputWidth, Width);
        var h = requestedOutputHeight == 0 ? Height : Math.Min(requestedOutputHeight, Height);
        if ((w == Width && h == Height) || SupportsLinearBlit())
        {
            return (w, h);
        }

        if (Interlocked.Exchange(ref blitWarned, 1) == 0)
        {
            Log.Logger.LogWarning("Device cannot linearly blit {Format}; frames are read back at render size", ColorFormat);
        }

        return (Width, Height);
    }

    bool SupportsLinearBlit() => device.SupportsFormat(ColorFormat,
        FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit | FormatFeatureFlags.SampledImageFilterLinearBit,
        ImageTiling.Optimal);

    void ApplyOutputSize() => (OutputWidth, OutputHeight) = ResolveOutputSize();

    void CreateOutputImage()
    {
        if (OutputWidth == Width && OutputHeight == Height)
        {
            return;
        }

        var before = attachmentAllocationBytes;
        CreateImage(OutputWidth, OutputHeight, ColorFormat, SampleCountFlags.Count1Bit,
            ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit, MemoryPropertyFlags.DeviceLocalBit,
            out outputImage, out outputMemory);
        outputAllocationBytes = attachmentAllocationBytes - before;
    }

    void DestroyOutputImage()
    {
        if (!HasOutputImage)
        {
            return;
        }

        vk.DestroyImage(device.VkDevice, outputImage, null);
        vk.FreeMemory(device.VkDevice, outputMemory, null);
        outputImage = default;
        outputMemory = default;
        attachmentAllocationBytes -= outputAllocationBytes;
        outputAllocationBytes = 0;
    }

    void DestroyStagingBuffer()
    {
        vk.DestroyBuffer(device.VkDevice, stagingBuffer, null);
        vk.FreeMemory(device.VkDevice, stagingMemory, null);
        stagingAllocationBytes = 0;
    }

    /// <summary>Blits the resolved image (already TransferSrc) into the output image, leaving it TransferSrc.</summary>
    void RecordDownscale()
    {
        var toDst = OutputBarrier(ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0,
            AccessFlags.TransferWriteBit);
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0,
            0, null, 0, null, 1, &toDst);

        var layers = new ImageSubresourceLayers { AspectMask = ImageAspectFlags.ColorBit, LayerCount = 1 };
        ImageBlit blit = new() { SrcSubresource = layers, DstSubresource = layers };
        blit.SrcOffsets[1] = new Offset3D((int)Width, (int)Height, 1);
        blit.DstOffsets[1] = new Offset3D((int)OutputWidth, (int)OutputHeight, 1);
        vk.CmdBlitImage(commandBuffer, resolveColorImage, ImageLayout.TransferSrcOptimal, outputImage,
            ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

        var toSrc = OutputBarrier(ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit);
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit, 0,
            0, null, 0, null, 1, &toSrc);
    }

    ImageMemoryBarrier OutputBarrier(ImageLayout from, ImageLayout to, AccessFlags src, AccessFlags dst) => new()
    {
        SType = StructureType.ImageMemoryBarrier,
        OldLayout = from,
        NewLayout = to,
        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
        Image = outputImage,
        SubresourceRange = new ImageSubresourceRange
        {
            AspectMask = ImageAspectFlags.ColorBit,
            LevelCount = 1,
            LayerCount = 1
        },
        SrcAccessMask = src,
        DstAccessMask = dst
    };
}
