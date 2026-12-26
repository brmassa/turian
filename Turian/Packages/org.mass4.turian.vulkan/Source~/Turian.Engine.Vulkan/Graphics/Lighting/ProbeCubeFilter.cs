namespace Turian.Engine.Core;

/// <summary>The pipelines that turn a captured or generated cube into a prefiltered slot of the cube array.</summary>
sealed class ProbeCubeFilter : IDisposable
{
    /// <summary>Prefiltered mips: GGX roughness 0 to 1 and the diffuse one.</summary>
    public const uint Mips = 6;

    readonly Vulkan vulkan;

    /// <summary>Binds two storage images, of one mip and the next.</summary>
    public ComputePipeline Downsample { get; }

    /// <summary>Writes one prefiltered mip.</summary>
    public ComputePipeline Prefilter { get; }

    /// <summary>Linear sampler with linear mips, clamped.</summary>
    public Sampler Sampler { get; }

    readonly ProbeDescriptors downsampleLayout;
    readonly ProbeDescriptors prefilterLayout;

    /// <summary>Builds the two pipelines.</summary>
    public ProbeCubeFilter(Vulkan vulkan)
    {
        this.vulkan = vulkan;
        downsampleLayout = new ProbeDescriptors(vulkan, 1, ShaderStageFlags.ComputeBit,
            DescriptorType.StorageImage, DescriptorType.StorageImage);
        prefilterLayout = new ProbeDescriptors(vulkan, 1, ShaderStageFlags.ComputeBit,
            DescriptorType.SampledImage, DescriptorType.Sampler, DescriptorType.StorageImage);
        Downsample = new ComputePipeline(vulkan, "cubeMips.comp.spv", [downsampleLayout.Layout]);
        Prefilter = new ComputePipeline(vulkan, "cubePrefilter.comp.spv", [prefilterLayout.Layout], 2 * sizeof(uint));
        Sampler = ProbeDescriptors.LinearSampler(vulkan);
    }

    /// <inheritdoc />
    public unsafe void Dispose()
    {
        Downsample.Dispose();
        Prefilter.Dispose();
        downsampleLayout.Dispose();
        prefilterLayout.Dispose();
        vulkan.Vk.DestroySampler(vulkan.Device.VkDevice, Sampler, null);
    }
}

/// <summary>
/// An unfiltered cube with its mip chain, and the sets that prefilter it into one slot of a cube array of
/// <see cref="ProbeCubeFilter.Mips"/> mips. Its mip 0 is written by the fill shader or by drawing the six faces.
/// </summary>
sealed class ProbeCube : IDisposable
{
    readonly Vulkan vulkan;
    readonly ProbeCubeFilter filter;
    readonly GpuImage array;
    readonly ProbeDescriptors downsampleSets;
    readonly ProbeDescriptors prefilterSets;
    readonly DescriptorSet[] downsample;
    readonly DescriptorSet[] prefilter = new DescriptorSet[ProbeCubeFilter.Mips];

    /// <summary>The cube.</summary>
    public GpuImage Image { get; }

    /// <summary>The face size of mip 0, a power of two.</summary>
    public uint Size { get; }

    /// <summary>Creates the cube and points the sets at it and at <paramref name="array"/>.</summary>
    public ProbeCube(Vulkan vulkan, ProbeCubeFilter filter, uint size, GpuImage array)
    {
        this.vulkan = vulkan;
        this.filter = filter;
        this.array = array;
        Size = size;
        var mips = (uint)BitOperations.Log2(size) + 1;
        Image = new GpuImage(vulkan, new Extent2D(size, size), HdrTarget.Format,
            ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.ColorAttachmentBit,
            ImageViewType.TypeCube, 6, mips);
        downsample = new DescriptorSet[mips - 1];
        downsampleSets = new ProbeDescriptors(vulkan, downsample.Length, ShaderStageFlags.ComputeBit,
            DescriptorType.StorageImage, DescriptorType.StorageImage);
        for (var i = 0; i < downsample.Length; i++)
        {
            downsample[i] = downsampleSets.Allocate();
            downsampleSets.Image(downsample[i], 0, Image.MipView((uint)i));
            downsampleSets.Image(downsample[i], 1, Image.MipView((uint)i + 1));
        }

        prefilterSets = new ProbeDescriptors(vulkan, prefilter.Length, ShaderStageFlags.ComputeBit,
            DescriptorType.SampledImage, DescriptorType.Sampler, DescriptorType.StorageImage);
        for (var i = 0; i < prefilter.Length; i++)
        {
            prefilter[i] = prefilterSets.Allocate();
            prefilterSets.Image(prefilter[i], 0, Image.View);
            prefilterSets.Sampler(prefilter[i], 1, filter.Sampler);
            prefilterSets.Image(prefilter[i], 2, array.MipView((uint)i));
        }
    }

    /// <summary>
    /// Builds the mips from mip 0 and prefilters them into <paramref name="slot"/> of the array. Both images are left
    /// shader-readable.
    /// </summary>
    public void Filter(CommandBuffer commandBuffer, uint slot)
    {
        var vk = vulkan.Vk;
        filter.Downsample.Bind(commandBuffer);
        for (var i = 0; i < downsample.Length; i++)
        {
            Storage(commandBuffer, Image);
            filter.Downsample.BindSet(commandBuffer, downsample[i]);
            var groups = Groups(Size >> (i + 1));
            vk.CmdDispatch(commandBuffer, groups, groups, 6);
        }

        Sampled(commandBuffer, Image);
        Storage(commandBuffer, array);
        filter.Prefilter.Bind(commandBuffer);
        for (var mip = 0; mip < prefilter.Length; mip++)
        {
            filter.Prefilter.BindSet(commandBuffer, prefilter[mip]);
            filter.Prefilter.Push(commandBuffer, new Push((uint)mip, slot * 6));
            var groups = Groups(array.Extent.Width >> mip);
            vk.CmdDispatch(commandBuffer, groups, groups, 6);
        }

        Sampled(commandBuffer, array);
    }

    /// <summary>Moves an image to the general layout for compute reads and writes, after earlier ones.</summary>
    public static void Storage(CommandBuffer commandBuffer, GpuImage image) =>
        image.Transition(commandBuffer, ImageLayout.General, PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit);

    /// <summary>Makes an image readable by fragment and compute shaders.</summary>
    public static void Sampled(CommandBuffer commandBuffer, GpuImage image) =>
        image.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderSampledReadBit);

    /// <inheritdoc />
    public void Dispose()
    {
        downsampleSets.Dispose();
        prefilterSets.Dispose();
        Image.Dispose();
    }

    static uint Groups(uint size) => (Math.Max(size, 1) + 7) / 8;

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Push(uint Mip, uint Layer);
}
