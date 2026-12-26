namespace Turian.Engine.Core;

/// <summary>A descriptor set layout with a pool of its sets, for the probe pass's small shaders.</summary>
sealed unsafe class ProbeDescriptors : IDisposable
{
    readonly Vulkan vulkan;
    readonly DescriptorType[] types;
    readonly DescriptorSetLayout layout;
    readonly DescriptorPool pool;

    /// <summary>The layout pipelines are built with.</summary>
    public Silk.NET.Vulkan.DescriptorSetLayout Layout => layout.GetDescriptorSetLayout();

    /// <summary>Builds the layout, binding i of type <paramref name="bindings"/>[i], and room for the sets.</summary>
    public ProbeDescriptors(Vulkan vulkan, int sets, ShaderStageFlags stages, params DescriptorType[] bindings)
    {
        this.vulkan = vulkan;
        types = bindings;
        var builder = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device);
        var sizes = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device).SetMaxSets((uint)sets);
        for (var i = 0; i < bindings.Length; i++)
        {
            _ = builder.AddBinding((uint)i, bindings[i], stages);
            _ = sizes.AddPoolSize(bindings[i], (uint)sets);
        }

        layout = builder.Build();
        pool = sizes.Build();
    }

    /// <summary>Allocates one set; write every binding before it is bound.</summary>
    public DescriptorSet Allocate()
    {
        DescriptorSet set = default;
        if (!new DescriptorSetWriter(vulkan.Vk, vulkan.Device, layout)
                .Build(pool, layout.GetDescriptorSetLayout(), ref set))
        {
            throw new VulkanException("Probe descriptor allocation failed.");
        }

        return set;
    }

    /// <summary>Writes an image; storage images are expected in the general layout, others shader-read.</summary>
    public void Image(DescriptorSet set, int binding, ImageView view)
    {
        var info = new DescriptorImageInfo
        {
            ImageView = view,
            ImageLayout = types[binding] == DescriptorType.StorageImage
                ? ImageLayout.General
                : ImageLayout.ShaderReadOnlyOptimal,
        };
        Write(set, binding, &info, null);
    }

    /// <summary>Writes a sampler.</summary>
    public void Sampler(DescriptorSet set, int binding, Sampler sampler)
    {
        var info = new DescriptorImageInfo { Sampler = sampler };
        Write(set, binding, &info, null);
    }

    /// <summary>Writes a whole buffer.</summary>
    public void Buffer(DescriptorSet set, int binding, Buffer buffer)
    {
        var info = buffer.DescriptorInfo();
        Write(set, binding, null, &info);
    }

    /// <summary>A linear, mipmapped sampler that clamps, or repeats horizontally for panoramas.</summary>
    public static Sampler LinearSampler(Vulkan vulkan, SamplerAddressMode horizontal = SamplerAddressMode.ClampToEdge)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = horizontal,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = Vk.LodClampNone,
        };
        if (vulkan.Vk.CreateSampler(vulkan.Device.VkDevice, in info, null, out var sampler) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create a probe sampler.");
        }

        return sampler;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pool.Dispose();
        layout.Dispose();
    }

    void Write(DescriptorSet set, int binding, DescriptorImageInfo* image, DescriptorBufferInfo* buffer)
    {
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = (uint)binding,
            DescriptorCount = 1,
            DescriptorType = types[binding],
            PImageInfo = image,
            PBufferInfo = buffer,
        };
        vulkan.Vk.UpdateDescriptorSets(vulkan.Device.VkDevice, 1, &write, 0, null);
    }
}
