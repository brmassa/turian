namespace Turian.Engine.Core;

/// <summary>
/// The irradiance and distance atlases, the capture arrays of one frame's probes and the two blend shaders.
/// </summary>
sealed class IrradianceAtlas : IDisposable
{
    /// <summary>The probes one frame can capture.</summary>
    public const int Captures = 8;

    /// <summary>The face size of a probe capture.</summary>
    public const uint FaceSize = 16;

    const uint ProbesPerRow = 128;
    const uint IrradianceTile = 8;
    const uint DistanceTile = 16;
    const int MaxUpdates = Captures + IrradianceVolumeSet.MaxVolumes * ProbeGrid.MaxProbes;

    readonly Vulkan vulkan;
    readonly ProbeDescriptors sets;
    readonly ComputePipeline irradiancePipeline;
    readonly ComputePipeline distancePipeline;
    readonly Buffer[] updates;
    readonly DescriptorSet[] irradianceSets;
    readonly DescriptorSet[] distanceSets;
    bool clear;

    /// <summary>The irradiance atlas, null until <see cref="Ensure"/>.</summary>
    public GpuImage? Irradiance { get; private set; }

    /// <summary>The distance atlas.</summary>
    public GpuImage? Distance { get; private set; }

    /// <summary>The captured colour, six layers per probe.</summary>
    public GpuImage? Color { get; private set; }

    /// <summary>The captured depth, six layers per probe.</summary>
    public GpuImage? Depth { get; private set; }

    public IrradianceAtlas(Vulkan vulkan, int slots)
    {
        this.vulkan = vulkan;
        sets = new ProbeDescriptors(vulkan, slots * 2, ShaderStageFlags.ComputeBit,
            DescriptorType.StorageBuffer, DescriptorType.SampledImage, DescriptorType.StorageImage);
        irradiancePipeline = new ComputePipeline(vulkan, "probeIrradiance.comp.spv", [sets.Layout]);
        distancePipeline = new ComputePipeline(vulkan, "probeDistance.comp.spv", [sets.Layout]);
        updates = new Buffer[slots];
        irradianceSets = new DescriptorSet[slots];
        distanceSets = new DescriptorSet[slots];
        for (var i = 0; i < slots; i++)
        {
            updates[i] = new Buffer(vulkan, (ulong)(MaxUpdates * Unsafe.SizeOf<Update>()), 1,
                BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _ = updates[i].Map();
            irradianceSets[i] = sets.Allocate();
            distanceSets[i] = sets.Allocate();
            sets.Buffer(irradianceSets[i], 0, updates[i]);
            sets.Buffer(distanceSets[i], 0, updates[i]);
        }
    }

    /// <summary>One entry of <c>ProbeUpdate</c> in probeCommon.slang.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Update(uint Index, uint Layer, uint Capture, float Hysteresis,
        float MaxDistance = 0f, float Near = ProbeCapture.Near, float Far = ProbeCapture.Far, float Unused = 0f);

    /// <summary>This frame slot's updates, to fill before <see cref="Blend"/>.</summary>
    public Span<Update> Updates(int slot) => updates[slot].AsSpan<Update>();

    /// <summary>
    /// Makes the atlases hold the volumes and empties them on request. Returns true when the atlas images were
    /// replaced; the device is idle then.
    /// </summary>
    public bool Ensure(int layers, int largestGrid, bool empty)
    {
        var rows = ((uint)largestGrid + ProbesPerRow - 1) / ProbesPerRow;
        clear |= empty;
        if (Irradiance?.Layers == (uint)layers && Irradiance.Extent.Height == rows * IrradianceTile)
        {
            return false;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        Irradiance?.Dispose();
        Distance?.Dispose();
        Irradiance = Atlas(IrradianceTile, rows, (uint)layers);
        Distance = Atlas(DistanceTile, rows, (uint)layers);
        clear = true;
        CreateCaptures();
        for (var i = 0; i < updates.Length; i++)
        {
            sets.Image(irradianceSets[i], 1, Color!.View);
            sets.Image(irradianceSets[i], 2, Irradiance.View);
            sets.Image(distanceSets[i], 1, Depth!.View);
            sets.Image(distanceSets[i], 2, Distance.View);
        }

        return true;
    }

    /// <summary>Empties the atlases when asked to, leaving them readable.</summary>
    public void Initialise(CommandBuffer commandBuffer)
    {
        if (!clear)
        {
            return;
        }

        clear = false;
        Irradiance!.Clear(commandBuffer, default);
        Distance!.Clear(commandBuffer, default);
        ProbeCube.Sampled(commandBuffer, Irradiance);
        ProbeCube.Sampled(commandBuffer, Distance);
    }

    /// <summary>Blends the captures into the atlases, after the captures were drawn.</summary>
    public void Blend(CommandBuffer commandBuffer, int slot, uint count)
    {
        var vk = vulkan.Vk;
        ProbeCube.Sampled(commandBuffer, Color!);
        ProbeCube.Sampled(commandBuffer, Depth!);
        ProbeCube.Storage(commandBuffer, Irradiance!);
        ProbeCube.Storage(commandBuffer, Distance!);
        irradiancePipeline.Bind(commandBuffer);
        irradiancePipeline.BindSet(commandBuffer, irradianceSets[slot]);
        vk.CmdDispatch(commandBuffer, 1, 1, count);
        distancePipeline.Bind(commandBuffer);
        distancePipeline.BindSet(commandBuffer, distanceSets[slot]);
        vk.CmdDispatch(commandBuffer, 2, 2, count);
        ProbeCube.Sampled(commandBuffer, Irradiance!);
        ProbeCube.Sampled(commandBuffer, Distance!);
    }

    /// <summary>Destroys the images; the device is idle.</summary>
    public void Release()
    {
        Irradiance?.Dispose();
        Distance?.Dispose();
        Color?.Dispose();
        Depth?.Dispose();
        (Irradiance, Distance, Color, Depth) = (null, null, null, null);
        clear = false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Release();
        irradiancePipeline.Dispose();
        distancePipeline.Dispose();
        sets.Dispose();
        foreach (var buffer in updates)
        {
            buffer.Dispose();
        }
    }

    GpuImage Atlas(uint tile, uint rows, uint layers) => new(vulkan,
        new Extent2D(ProbesPerRow * tile, rows * tile), HdrTarget.Format,
        ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit,
        ImageViewType.Type2DArray, layers);

    void CreateCaptures()
    {
        var extent = new Extent2D(FaceSize, FaceSize);
        Color ??= new GpuImage(vulkan, extent, HdrTarget.Format,
            ImageUsageFlags.SampledBit | ImageUsageFlags.ColorAttachmentBit, ImageViewType.Type2DArray, Captures * 6);
        Depth ??= new GpuImage(vulkan, extent, vulkan.Device.FindDepthFormat(),
            ImageUsageFlags.SampledBit | ImageUsageFlags.DepthStencilAttachmentBit, ImageViewType.Type2DArray,
            Captures * 6);
    }
}
