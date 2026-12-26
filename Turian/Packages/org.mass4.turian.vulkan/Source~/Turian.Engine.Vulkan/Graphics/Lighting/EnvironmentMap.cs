namespace Turian.Engine.Core;

/// <summary>
/// The environment array (slot 0 the sky, then the reflection probes) and the sky's own cube, regenerated only when
/// the environment's inputs change.
/// </summary>
sealed class EnvironmentMap : IDisposable
{
    /// <summary>Cube slots of the array: the environment and the reflection probes.</summary>
    public const int Slots = 9;

    /// <summary>The strength of the default gradient of a scene without an environment.</summary>
    public const float DefaultIntensity = 0.2f;

    const uint GradientSize = 128;
    const uint PanoramaSize = 512;

    static readonly EnvironmentComponent Default = new();

    readonly Vulkan vulkan;
    readonly ProbeCubeFilter filter;
    readonly ProbeDescriptors fillSets;
    readonly ComputePipeline fill;
    readonly DescriptorSet fillSet;
    readonly Sampler panoramaSampler;
    readonly GpuImage blank;
    TextureAsset? asset;
    Inputs inputs;
    Texture? bound;
    bool dirty;
    bool clearArray;

    /// <summary>The prefiltered cube array, lighting.slang's <c>environmentMaps</c>.</summary>
    public GpuImage? Array { get; private set; }

    /// <summary>The unfiltered sky.</summary>
    public ProbeCube? Sky { get; private set; }

    /// <summary>Changes each time the sky or the array is regenerated.</summary>
    public int Version { get; private set; }

    /// <summary>The factor the sky's colours are multiplied by.</summary>
    public float Intensity { get; private set; }

    /// <summary>Builds the fill pipeline; the images appear on the first <see cref="Prepare"/>.</summary>
    public EnvironmentMap(Vulkan vulkan, ProbeCubeFilter filter)
    {
        this.vulkan = vulkan;
        this.filter = filter;
        fillSets = new ProbeDescriptors(vulkan, 1, ShaderStageFlags.ComputeBit,
            DescriptorType.StorageImage, DescriptorType.SampledImage, DescriptorType.Sampler);
        fill = new ComputePipeline(vulkan, "environmentFill.comp.spv", [fillSets.Layout],
            (uint)Unsafe.SizeOf<FillPush>());
        fillSet = fillSets.Allocate();
        panoramaSampler = ProbeDescriptors.LinearSampler(vulkan, SamplerAddressMode.Repeat);
        fillSets.Sampler(fillSet, 2, panoramaSampler);
        blank = new GpuImage(vulkan, new Extent2D(1, 1), HdrTarget.Format,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
        vulkan.Device.RunOnce(commandBuffer =>
        {
            blank.Clear(commandBuffer, default);
            ProbeCube.Sampled(commandBuffer, blank);
        });
    }

    /// <summary>
    /// Follows the scene's environment. Returns true when images were replaced, so the sets sampling them are stale;
    /// the device is idle then.
    /// </summary>
    public bool Prepare(EnvironmentComponent? environment, AssetDatabase assets, uint probeSize)
    {
        var component = environment ?? Default;
        Intensity = environment?.Intensity ?? DefaultIntensity;
        var texture = Resolve(component, assets);
        var next = new Inputs(component.SkyColor, component.HorizonColor, component.GroundColor,
            component.Rotation * (MathF.PI / 180f), texture);
        var size = texture is null ? GradientSize : PanoramaSize;
        var replaced = Array?.Extent.Width != probeSize || Sky?.Size != size;
        if (replaced || !ReferenceEquals(bound, texture))
        {
            _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        }

        if (replaced)
        {
            Recreate(probeSize, size);
        }

        if (replaced || !ReferenceEquals(bound, texture))
        {
            bound = texture;
            fillSets.Image(fillSet, 1, texture?.DescriptorInfo.ImageView ?? blank.View);
        }

        if (replaced || inputs != next)
        {
            inputs = next;
            dirty = true;
            Version++;
        }

        return replaced;
    }

    /// <summary>Regenerates the sky and its slot of the array when the inputs changed; true when it did.</summary>
    public bool Record(CommandBuffer commandBuffer)
    {
        var (array, sky) = (Array!, Sky!);
        if (clearArray)
        {
            clearArray = false;
            array.Clear(commandBuffer, default);
            ProbeCube.Sampled(commandBuffer, array);
        }

        if (!dirty)
        {
            return false;
        }

        dirty = false;
        ProbeCube.Storage(commandBuffer, sky.Image);
        fill.Bind(commandBuffer);
        fill.BindSet(commandBuffer, fillSet);
        fill.Push(commandBuffer, new FillPush(inputs.Sky, inputs.Horizon, inputs.Ground, inputs.Rotation,
            inputs.Texture is null ? 0u : 1u));
        var groups = (sky.Size + 7) / 8;
        vulkan.Vk.CmdDispatch(commandBuffer, groups, groups, 6);
        sky.Filter(commandBuffer, 0);
        return true;
    }

    /// <inheritdoc />
    public unsafe void Dispose()
    {
        Sky?.Dispose();
        Array?.Dispose();
        blank.Dispose();
        fill.Dispose();
        fillSets.Dispose();
        vulkan.Vk.DestroySampler(vulkan.Device.VkDevice, panoramaSampler, null);
    }

    void Recreate(uint probeSize, uint skySize)
    {
        Sky?.Dispose();
        if (Array?.Extent.Width != probeSize)
        {
            Array?.Dispose();
            Array = new GpuImage(vulkan, new Extent2D(probeSize, probeSize), HdrTarget.Format,
                ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit,
                ImageViewType.TypeCubeArray, Slots * 6, ProbeCubeFilter.Mips);
            clearArray = true;
        }

        Sky = new ProbeCube(vulkan, filter, skySize, Array);
        fillSets.Image(fillSet, 0, Sky.Image.MipView(0));
    }

    // The handle is kept, so a steady frame neither allocates nor reloads; a missing texture leaves the gradient.
    Texture? Resolve(EnvironmentComponent component, AssetDatabase assets)
    {
        if (component.Source != EnvironmentSource.Texture || component.Texture is not { IsEmpty: false } reference)
        {
            return null;
        }

        if (asset?.Id != reference.AssetId)
        {
            asset = new TextureAsset { Id = reference.AssetId };
        }

        return asset.GetContent(vulkan, assets);
    }

    readonly record struct Inputs(Vector4 Sky, Vector4 Horizon, Vector4 Ground, float Rotation, Texture? Texture);

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct FillPush(Vector4 Sky, Vector4 Horizon, Vector4 Ground, float Rotation, uint Source);
}
