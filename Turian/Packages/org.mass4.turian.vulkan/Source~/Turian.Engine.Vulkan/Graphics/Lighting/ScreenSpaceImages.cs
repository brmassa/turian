namespace Turian.Engine.Core;

/// <summary>
/// The single-sample images of the screen-space effects for one view size and quality. An effect that is off has none.
/// </summary>
sealed class ScreenSpaceImages : IDisposable
{
    const PipelineStageFlags2 readers =
        PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.FragmentShaderBit;

    /// <summary>The prepass normal and roughness.</summary>
    public GpuImage Normals { get; }

    /// <summary>The prepass depth.</summary>
    public GpuImage Depth { get; }

    /// <summary>The noisy ambient visibility, at the trace resolution.</summary>
    public GpuImage? RawOcclusion { get; }

    /// <summary>The denoised ambient visibility the lit shaders sample.</summary>
    public GpuImage? Occlusion { get; }

    /// <summary>The reflection trace, at the trace resolution.</summary>
    public GpuImage? Trace { get; }

    /// <summary>The filtered reflections of this frame and the one before, which take turns.</summary>
    public GpuImage[]? History { get; }

    /// <summary>How far each pixel's surface moved since the previous frame; see <see cref="MotionPass"/>.</summary>
    public GpuImage? Motion { get; }

    /// <summary>
    /// Creates the images; those sampled without being written first start neutral and in the shader-read layout.
    /// </summary>
    public ScreenSpaceImages(Vulkan vulkan, Extent2D extent, ScreenSpaceQuality? occlusion,
        ScreenSpaceQuality? reflections, bool motion)
    {
        const ImageUsageFlags computed = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit;
        const ImageUsageFlags lit = computed | ImageUsageFlags.TransferDstBit;
        // Multisampled normals are picked by a compute shader, whose storage format cannot be the attachment's.
        Normals = vulkan.Device.MsaaSamples == SampleCountFlags.Count1Bit
            ? new GpuImage(vulkan, extent, ScenePasses.NormalRoughnessFormat,
                ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit)
            : new GpuImage(vulkan, extent, HdrTarget.Format, computed);
        Depth = new GpuImage(vulkan, extent, vulkan.Device.FindDepthFormat(),
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit);
        if (occlusion is { } ao)
        {
            RawOcclusion = new GpuImage(vulkan, Scaled(extent, ao.Scale), Format.R8G8B8A8Unorm, computed);
            Occlusion = new GpuImage(vulkan, extent, Format.R8G8B8A8Unorm, lit);
        }

        if (reflections is { } ssr)
        {
            Trace = new GpuImage(vulkan, Scaled(extent, ssr.Scale), HdrTarget.Format, computed);
            History =
            [
                new GpuImage(vulkan, extent, HdrTarget.Format, lit),
                new GpuImage(vulkan, extent, HdrTarget.Format, lit),
            ];
        }

        if (motion)
        {
            Motion = new GpuImage(vulkan, extent, MotionPass.Format, ImageUsageFlags.ColorAttachmentBit
                | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
        }

        vulkan.Device.RunOnce(commandBuffer =>
        {
            Neutral(commandBuffer, Occlusion, 1f);
            Neutral(commandBuffer, History?[0], 0f);
            Neutral(commandBuffer, History?[1], 0f);
            Neutral(commandBuffer, Motion, MotionPass.Still);
        });
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Normals.Dispose();
        Depth.Dispose();
        RawOcclusion?.Dispose();
        Occlusion?.Dispose();
        Trace?.Dispose();
        History?[0].Dispose();
        History?[1].Dispose();
        Motion?.Dispose();
    }

    static Extent2D Scaled(Extent2D extent, float scale) => new(
        Math.Max(1u, (uint)MathF.Ceiling(extent.Width * scale)),
        Math.Max(1u, (uint)MathF.Ceiling(extent.Height * scale)));

    static void Neutral(CommandBuffer commandBuffer, GpuImage? image, float value)
    {
        if (image is null)
        {
            return;
        }

        image.Clear(commandBuffer, new ClearColorValue(value, value, value, value));
        image.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal, readers, AccessFlags2.ShaderSampledReadBit);
    }
}
