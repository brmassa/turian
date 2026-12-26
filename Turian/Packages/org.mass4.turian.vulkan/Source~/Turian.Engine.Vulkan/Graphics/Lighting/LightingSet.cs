namespace Turian.Engine.Core;

/// <summary>The images of set 3 a pass can provide; the values are the binding numbers of lighting.slang.</summary>
enum LightingBinding
{
    CascadeMaps = 1,
    PointShadowMaps = 2,
    AmbientOcclusion = 6,
    ScreenReflections = 7,
    EnvironmentMaps = 8,
    ProbeIrradiance = 9,
    ProbeDistance = 10,
}

/// <summary>
/// Set 3 of every lit pipeline: the lighting UBO, the samplers and the images the passes produce. Every binding holds a
/// neutral image until a pass replaces it, so it is always valid. Each frame slot has its own sets, one for the camera
/// and one for probe captures.
/// </summary>
sealed unsafe class LightingSet : IDisposable
{
    const int BindingCount = 11;
    const uint CubeMips = 6;
    const float FlatAmbient = 0.02f;

    static readonly LightingBinding[] Images = Enum.GetValues<LightingBinding>();

    readonly Vulkan vulkan;
    readonly Vk vk;
    readonly DescriptorPool pool;
    readonly GpuImage[] neutral = new GpuImage[BindingCount];
    readonly ImageView[] wanted = new ImageView[BindingCount];
    readonly Sampler shadowSampler;
    readonly Sampler linearClamp;
    readonly Sampler pointClamp;
    readonly Slot[] slots;

    sealed class Slot(Buffer camera, Buffer capture)
    {
        public readonly Buffer Camera = camera;
        public readonly Buffer Capture = capture;
        public readonly ImageView[] Written = new ImageView[BindingCount];
        public DescriptorSet CameraSet;
        public DescriptorSet CaptureSet;
    }

    /// <summary>The layout of set 3.</summary>
    public DescriptorSetLayout Layout { get; }

    /// <summary>Creates the layout, neutral images and each slot's sets.</summary>
    public LightingSet(Vulkan vulkan, int slotCount)
    {
        this.vulkan = vulkan;
        vk = vulkan.Vk;
        var stages = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit;
        var builder = new DescriptorSetLayoutBuilder(vk, vulkan.Device)
            .AddBinding(0, DescriptorType.UniformBuffer, stages)
            .AddBinding(3, DescriptorType.Sampler, stages)
            .AddBinding(4, DescriptorType.Sampler, stages)
            .AddBinding(5, DescriptorType.Sampler, stages);
        foreach (var binding in Images)
        {
            _ = builder.AddBinding((uint)binding, DescriptorType.SampledImage, stages);
        }

        Layout = builder.Build();
        shadowSampler = CreateSampler(Filter.Linear, compare: true);
        linearClamp = CreateSampler(Filter.Linear, compare: false);
        pointClamp = CreateSampler(Filter.Nearest, compare: false);
        CreateNeutralImages();

        var sets = (uint)slotCount * 2;
        pool = new DescriptorPoolBuilder(vk, vulkan.Device)
            .SetMaxSets(sets)
            .AddPoolSize(DescriptorType.UniformBuffer, sets)
            .AddPoolSize(DescriptorType.Sampler, sets * 3)
            .AddPoolSize(DescriptorType.SampledImage, sets * (uint)Images.Length)
            .Build();
        slots = new Slot[slotCount];
        for (var i = 0; i < slotCount; i++)
        {
            var slot = slots[i] = new Slot(CreateBuffer(), CreateBuffer());
            slot.CameraSet = CreateSet(slot.Camera);
            slot.CaptureSet = CreateSet(slot.Capture);
        }
    }

    /// <summary>The set the camera's passes bind.</summary>
    public DescriptorSet Camera(int slot) => slots[slot].CameraSet;

    /// <summary>The set probe captures bind: the same images, with screen-space features off.</summary>
    public DescriptorSet Capture(int slot) => slots[slot].CaptureSet;

    /// <summary>
    /// Puts <paramref name="view"/>, in the shader-read layout while sampled, at a binding from the next
    /// <see cref="Upload"/> on. A default view restores the neutral image.
    /// </summary>
    public void Set(LightingBinding binding, ImageView view) =>
        wanted[(int)binding] = view.Handle == 0 ? neutral[(int)binding].View : view;

    /// <summary>
    /// Writes a slot's UBOs and changed images. Call it before the frame binds the slot's sets: the GPU must be done
    /// with the slot, and updating a bound set invalidates the command buffer.
    /// </summary>
    public void Upload(int frameSlot, in LightingUbo lighting)
    {
        var slot = slots[frameSlot];
        slot.Camera.AsSpan<LightingUbo>()[0] = lighting;
        var capture = lighting;
        capture.Features = new Vector4(0f, 0f, 0f, 1f);
        slot.Capture.AsSpan<LightingUbo>()[0] = capture;
        foreach (var binding in Images)
        {
            var view = wanted[(int)binding];
            if (slot.Written[(int)binding].Handle == view.Handle)
            {
                continue;
            }

            slot.Written[(int)binding] = view;
            WriteImage(slot.CameraSet, (uint)binding, view);
            WriteImage(slot.CaptureSet, (uint)binding, view);
        }
    }

    /// <summary>Makes the next <see cref="Upload"/> rewrite every image, since a new view may reuse a freed handle.</summary>
    public void Invalidate()
    {
        foreach (var slot in slots)
        {
            Array.Clear(slot.Written);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pool.Dispose();
        Layout.Dispose();
        foreach (var slot in slots)
        {
            slot.Camera.Dispose();
            slot.Capture.Dispose();
        }

        foreach (var image in neutral)
        {
            image?.Dispose();
        }

        vk.DestroySampler(vulkan.Device.VkDevice, shadowSampler, null);
        vk.DestroySampler(vulkan.Device.VkDevice, linearClamp, null);
        vk.DestroySampler(vulkan.Device.VkDevice, pointClamp, null);
    }

    void CreateNeutralImages()
    {
        Add(LightingBinding.CascadeMaps, Format.D32Sfloat, ImageViewType.Type2DArray);
        Add(LightingBinding.PointShadowMaps, Format.D16Unorm, ImageViewType.TypeCubeArray, layers: 6);
        Add(LightingBinding.AmbientOcclusion, Format.R8Unorm, ImageViewType.Type2D);
        Add(LightingBinding.ScreenReflections, Format.R16G16B16A16Sfloat, ImageViewType.Type2D);
        Add(LightingBinding.EnvironmentMaps, Format.R16G16B16A16Sfloat, ImageViewType.TypeCubeArray, layers: 6,
            size: 1u << (int)(CubeMips - 1), mips: CubeMips);
        Add(LightingBinding.ProbeIrradiance, Format.R16G16B16A16Sfloat, ImageViewType.Type2DArray);
        Add(LightingBinding.ProbeDistance, Format.R16G16Sfloat, ImageViewType.Type2DArray);
        vulkan.Device.RunOnce(commandBuffer =>
        {
            foreach (var binding in Images)
            {
                var image = neutral[(int)binding];
                // Far depth and open sky occlusion are 1; the environment is a dim flat ambient, so a scene without
                // lights stays visible; everything else is black.
                var value = binding switch
                {
                    LightingBinding.CascadeMaps or LightingBinding.PointShadowMaps
                        or LightingBinding.AmbientOcclusion => 1f,
                    LightingBinding.EnvironmentMaps => FlatAmbient,
                    _ => 0f,
                };
                image.Clear(commandBuffer, new ClearColorValue(value, value, value, value));
                image.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
                    PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
                    AccessFlags2.ShaderSampledReadBit);
            }
        });
    }

    void Add(LightingBinding binding, Format format, ImageViewType type, uint layers = 1, uint size = 1,
        uint mips = 1)
    {
        var image = new GpuImage(vulkan, new Extent2D(size, size), format,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit, type, layers, mips);
        neutral[(int)binding] = image;
        wanted[(int)binding] = image.View;
    }

    Buffer CreateBuffer()
    {
        var buffer = new Buffer(vulkan, (ulong)Unsafe.SizeOf<LightingUbo>(), 1, BufferUsageFlags.UniformBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _ = buffer.Map();
        return buffer;
    }

    DescriptorSet CreateSet(Buffer buffer)
    {
        DescriptorSet set = default;
        if (!new DescriptorSetWriter(vk, vulkan.Device, Layout)
                .WriteBuffer(0, buffer.DescriptorInfo())
                .WriteImage(3, new DescriptorImageInfo { Sampler = shadowSampler })
                .WriteImage(4, new DescriptorImageInfo { Sampler = linearClamp })
                .WriteImage(5, new DescriptorImageInfo { Sampler = pointClamp })
                .Build(pool, Layout.GetDescriptorSetLayout(), ref set))
        {
            throw new VulkanException("Lighting descriptor allocation failed.");
        }

        return set;
    }

    void WriteImage(DescriptorSet set, uint binding, ImageView view)
    {
        var info = new DescriptorImageInfo { ImageLayout = ImageLayout.ShaderReadOnlyOptimal, ImageView = view };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &info,
        };
        vk.UpdateDescriptorSets(vulkan.Device.VkDevice, 1, &write, 0, null);
    }

    Sampler CreateSampler(Filter filter, bool compare)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = filter == Filter.Linear ? SamplerMipmapMode.Linear : SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            CompareEnable = compare ? Vk.True : Vk.False,
            CompareOp = compare ? CompareOp.LessOrEqual : CompareOp.Always,
            MaxLod = Vk.LodClampNone,
        };
        if (vk.CreateSampler(vulkan.Device.VkDevice, in info, null, out var sampler) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create a lighting sampler.");
        }

        return sampler;
    }
}
