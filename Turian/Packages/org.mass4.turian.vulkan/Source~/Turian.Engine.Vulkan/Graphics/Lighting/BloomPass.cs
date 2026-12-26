namespace Turian.Engine.Core;

/// <summary>Blurs the finished HDR scene into the glow the composite mixes in before the tone mapper.</summary>
sealed class BloomPass(Vulkan vulkan, Sampler sampler) : IDisposable
{
    const int MaxMips = 6;

    // The share of the wider glow at every step up: higher spreads the light further.
    const float Scatter = 0.65f;

    const PipelineStageFlags2 compute = PipelineStageFlags2.ComputeShaderBit;

    // Two sets read the scene's images, which take turns; then one per step down and one per step up.
    readonly ScreenSpaceStage stage = new(vulkan, "bloom.comp.spv", 2 + ((MaxMips - 1) * 2), 8,
        DescriptorType.SampledImage, DescriptorType.Sampler, DescriptorType.StorageImage);
    GpuImage? chain;

    /// <summary>The glow at half the scene's size, or null when it is off.</summary>
    public ImageView? View => chain?.LayerView(0);

    /// <summary>Points the pass at the scene's images; the device is idle.</summary>
    public void SetTarget(HdrTarget? target)
    {
        chain?.Dispose();
        chain = null;
        if (target is null)
        {
            return;
        }

        var extent = new Extent2D(Math.Max(1u, target.Extent.Width / 2), Math.Max(1u, target.Extent.Height / 2));
        var mips = Math.Min(MaxMips, BitOperations.Log2(Math.Min(extent.Width, extent.Height)) + 1);
        chain = new GpuImage(vulkan, extent, HdrTarget.Format, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
            mips: (uint)mips);
        for (var i = 0; i < 2; i++)
        {
            Write(i, new DescriptorImageInfo
            {
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
                ImageView = target.Resolved(i).View,
            }, 0);
        }

        for (var mip = 1; mip < mips; mip++)
        {
            Write(Down(mip), Mip(mip - 1), mip);
            Write(Up(mip - 1), Mip(mip), mip - 1);
        }
    }

    /// <summary>Computes the glow of the scene image with the given index, which is in the shader-read layout.</summary>
    public void Record(CommandBuffer commandBuffer, int image)
    {
        var mips = (int)chain!.Mips;
        for (var mip = 0; mip < mips; mip++)
        {
            Step(commandBuffer, mip == 0 ? image : Down(mip), mip == 0 ? 0u : 1u, mip);
        }

        for (var mip = mips - 2; mip >= 0; mip--)
        {
            Step(commandBuffer, Up(mip), 2, mip);
        }

        chain.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal, PipelineStageFlags2.FragmentShaderBit,
            AccessFlags2.ShaderSampledReadBit);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        chain?.Dispose();
        stage.Dispose();
    }

    static int Down(int mip) => 1 + mip;

    static int Up(int mip) => 1 + MaxMips + mip;

    DescriptorImageInfo Mip(int mip) =>
        new() { ImageLayout = ImageLayout.General, ImageView = chain!.LayerView(0, (uint)mip) };

    void Write(int set, DescriptorImageInfo source, int mip) =>
        stage.Write(set, [source, new DescriptorImageInfo { Sampler = sampler }, Mip(mip)]);

    void Step(CommandBuffer commandBuffer, int set, uint step, int mip)
    {
        chain!.Transition(commandBuffer, ImageLayout.General, compute, AccessFlags2.ShaderSampledReadBit
            | AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit);
        stage.Push(commandBuffer, new BloomPush(step, Scatter));
        stage.Dispatch(commandBuffer, set, new Extent2D(Math.Max(1u, chain.Extent.Width >> mip),
            Math.Max(1u, chain.Extent.Height >> mip)));
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct BloomPush(uint Step, float Scatter);
}
