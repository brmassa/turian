namespace Turian.Engine.Core;

/// <summary>
/// The geometry prepass, and the ambient occlusion and reflections computed from it, which the main pass samples.
/// Temporal antialiasing reads its depth and motion.
/// </summary>
sealed unsafe class ScreenSpacePass : IDisposable
{
    const float ssrDistance = 50f;
    const float ssrThickness = 0.2f;
    const float historyWeight = 0.9f;
    const float occlusionPower = 1f;

    readonly Vulkan vulkan;
    readonly LightingSet lighting;
    readonly Buffer[] uniforms;
    readonly Sampler sampler;
    readonly ScreenSpaceStage gtao;
    readonly ScreenSpaceStage denoise;
    readonly ScreenSpaceStage trace;
    readonly ScreenSpaceStage filter;
    readonly ScreenSpacePrepass prepass;
    MotionPass? motion;
    ScreenSpaceImages? images;
    ImagesKey built;
    ScreenSpaceQuality occlusionQuality;
    ScreenSpaceQuality reflectionQuality;
    int history;
    bool historyWritten;

    /// <summary>Creates what the pass needs for the frame slots in flight.</summary>
    public ScreenSpacePass(Vulkan vulkan, LightingSet lighting, int slots)
    {
        this.vulkan = vulkan;
        this.lighting = lighting;
        uniforms = new Buffer[slots];
        for (var i = 0; i < slots; i++)
        {
            uniforms[i] = new Buffer(vulkan, (ulong)Unsafe.SizeOf<LightingUbo>(), 1,
                BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _ = uniforms[i].Map();
        }

        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        if (vulkan.Vk.CreateSampler(vulkan.Device.VkDevice, in info, null, out sampler) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create the screen-space sampler.");
        }

        const DescriptorType read = DescriptorType.SampledImage;
        const DescriptorType write = DescriptorType.StorageImage;
        const DescriptorType linear = DescriptorType.Sampler;
        gtao = new ScreenSpaceStage(vulkan, "gtao.comp.spv", uniforms, 16, read, read, write);
        denoise = new ScreenSpaceStage(vulkan, "gtaoDenoise.comp.spv", uniforms, 0, read, read, read, write);
        trace = new ScreenSpaceStage(vulkan, "ssr.comp.spv", uniforms, 12, read, read, read, linear, write, read);
        filter = new ScreenSpaceStage(vulkan, "ssrFilter.comp.spv", uniforms, 4, read, read, read, read, linear,
            write, read);
        prepass = new ScreenSpacePrepass(vulkan, uniforms);
    }

    /// <summary>The uniforms of each frame slot, which hold the lighting block while there is a <see cref="Depth"/>.</summary>
    public Buffer[] Uniforms => uniforms;

    /// <summary>Reads images with bilinear filtering, up to their edges.</summary>
    public Sampler Sampler => sampler;

    /// <summary>The camera's depth with one sample, for the effects that read it.</summary>
    public GpuImage? Depth => images?.Depth;

    /// <summary>How far each pixel's surface moved, for the effects that follow it.</summary>
    public GpuImage? Motion => images?.Motion;

    /// <summary>Whether this frame's <see cref="Record"/> leaves the camera's depth in the host's attachment.</summary>
    public bool Prepasses { get; private set; }

    /// <summary>
    /// Sizes the screen maps and turns their features on in the lighting block. The prepass runs for the effects, or
    /// when <paramref name="depthWanted"/>.
    /// </summary>
    public void Prepare(SceneFrame frame, ref LightingUbo block, bool depthWanted)
    {
        if (frame.Quality is { AmbientOcclusion: RenderQuality.Off, ReadsMotion: false })
        {
            Release();
            Prepasses = depthWanted;
            if (depthWanted)
            {
                prepass.Prepare(frame, null);
            }

            return;
        }

        images = Resize(frame);
        Prepasses = true;
        prepass.Prepare(frame, images);
        history ^= 1;
        block.Features.X = images.Occlusion is null ? 0f : 1f;
        block.Features.Y = images.History is null ? 0f : 1f;
        uniforms[frame.Slot].AsSpan<LightingUbo>()[0] = block;
        WriteSets(frame, images);
    }

    /// <summary>Records the prepass and the screen-space effects, before the main pass samples them.</summary>
    public void Record(SceneFrame frame, Image depthImage, ImageView depthView)
    {
        if (!Prepasses)
        {
            return;
        }

        prepass.Record(frame, images, depthImage, depthView);
        frame.Mark("Geometry prepass");
        if (images is null)
        {
            return;
        }

        if (images.Motion is { } map && motion!.Record(frame, map))
        {
            frame.Mark("Object motion");
        }

        if (images.Occlusion is { } visibility)
        {
            RecordOcclusion(frame, images.RawOcclusion!, visibility);
            frame.Mark("Ambient occlusion");
        }

        if (images.History is { } results)
        {
            RecordReflections(frame, images.Trace!, results);
            frame.Mark("Reflections");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        images?.Dispose();
        gtao.Dispose();
        denoise.Dispose();
        trace.Dispose();
        filter.Dispose();
        motion?.Dispose();
        prepass.Dispose();
        foreach (var buffer in uniforms)
        {
            buffer.Dispose();
        }

        vulkan.Vk.DestroySampler(vulkan.Device.VkDevice, sampler, null);
    }

    ScreenSpaceImages Resize(SceneFrame frame)
    {
        var occlusion = frame.Quality.AmbientOcclusion;
        var reflections = frame.Quality.Reflections;
        var wanted = new ImagesKey(frame.Hdr.Extent.Width, frame.Hdr.Extent.Height, occlusion, reflections,
            frame.Quality.ReadsMotion);
        if (images is not null && built == wanted)
        {
            return images;
        }

        Release();
        built = wanted;
        occlusionQuality = ScreenSpaceQuality.For(occlusion);
        reflectionQuality = ScreenSpaceQuality.For(reflections);
        motion?.Reset();
        return new ScreenSpaceImages(vulkan, frame.Hdr.Extent,
            occlusion == RenderQuality.Off ? null : occlusionQuality,
            reflections == RenderQuality.Off ? null : reflectionQuality, frame.Quality.ReadsMotion);
    }

    void WriteSets(SceneFrame frame, ScreenSpaceImages images)
    {
        var slot = frame.Slot;
        if (images.Motion is not null)
        {
            motion ??= new MotionPass(vulkan, frame.Standard.InstanceLayout, uniforms.Length);
            motion.Prepare(slot, images.Depth);
        }

        var depth = Sampled(images.Depth);
        var normals = Sampled(images.Normals);
        if (images.Occlusion is { } visibility)
        {
            var raw = images.RawOcclusion!;
            gtao.Write(slot, [depth, normals, Storage(raw)]);
            denoise.Write(slot, [depth, normals, Sampled(raw), Storage(visibility)]);
            lighting.Set(LightingBinding.AmbientOcclusion, visibility.View);
        }

        if (images.History is { } results)
        {
            var traced = images.Trace!;
            var linear = new DescriptorImageInfo { Sampler = sampler };
            var moved = Sampled(images.Motion!);
            trace.Write(slot, [depth, normals, Sampled(frame.Hdr.Previous), linear, Storage(traced), moved]);
            filter.Write(slot,
            [
                depth, normals, Sampled(traced), Sampled(results[history ^ 1]), linear, Storage(results[history]),
                moved,
            ]);
            lighting.Set(LightingBinding.ScreenReflections, results[history].View);
        }
    }

    void Release()
    {
        if (images is null)
        {
            return;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        images.Dispose();
        images = null;
        historyWritten = false;
        lighting.Set(LightingBinding.AmbientOcclusion, default);
        lighting.Set(LightingBinding.ScreenReflections, default);
        lighting.Invalidate();
    }

    void RecordOcclusion(SceneFrame frame, GpuImage raw, GpuImage visibility)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        Write(commandBuffer, raw);
        gtao.Push(commandBuffer, new GtaoPush(occlusionQuality.Radius, occlusionPower, occlusionQuality.Slices,
            occlusionQuality.Steps));
        gtao.Dispatch(commandBuffer, frame.Slot, raw.Extent);
        Read(commandBuffer, raw);
        Write(commandBuffer, visibility);
        denoise.Dispatch(commandBuffer, frame.Slot, visibility.Extent);
        Read(commandBuffer, visibility);
    }

    void RecordReflections(SceneFrame frame, GpuImage traced, GpuImage[] results)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        Write(commandBuffer, traced);
        trace.Push(commandBuffer, new SsrPush(ssrDistance, ssrThickness, reflectionQuality.SsrSteps));
        trace.Dispatch(commandBuffer, frame.Slot, traced.Extent);
        Read(commandBuffer, traced);
        Write(commandBuffer, results[history]);
        filter.Push(commandBuffer, historyWritten && frame.Hdr.HistoryValid ? historyWeight : 0f);
        filter.Dispatch(commandBuffer, frame.Slot, results[history].Extent);
        Read(commandBuffer, results[history]);
        historyWritten = true;
    }

    static DescriptorImageInfo Sampled(GpuImage image) =>
        new() { ImageLayout = ImageLayout.ShaderReadOnlyOptimal, ImageView = image.View };

    static DescriptorImageInfo Storage(GpuImage image) =>
        new() { ImageLayout = ImageLayout.General, ImageView = image.View };

    static void Write(CommandBuffer commandBuffer, GpuImage image) =>
        image.Transition(commandBuffer, ImageLayout.General, PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderStorageWriteBit);

    static void Read(CommandBuffer commandBuffer, GpuImage image) =>
        image.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.FragmentShaderBit,
            AccessFlags2.ShaderSampledReadBit);

    readonly record struct ImagesKey(uint Width, uint Height, RenderQuality Occlusion, RenderQuality Reflections,
        bool Motion);

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct GtaoPush(float Radius, float Power, int Slices, int Steps);

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct SsrPush(float MaxDistance, float Thickness, int Steps);
}
