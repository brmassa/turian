namespace Turian.Engine.Core;

/// <summary>
/// A copy of the global UBO per view, so the vertex shaders of the standard and surface programs work unchanged in
/// every pass. Each frame slot holds its own copies.
/// </summary>
sealed class ViewUniforms : IDisposable
{
    /// <summary>The views one frame can hold.</summary>
    public const int Capacity = 96;

    readonly Buffer[] buffers;
    readonly DescriptorSet[][] sets;
    readonly DescriptorPool pool;
    int slot;
    int count;

    /// <summary>Allocates the buffers and one descriptor set of the global layout per view.</summary>
    public ViewUniforms(Vulkan vulkan, DescriptorSetLayout globalLayout, int slots)
    {
        var size = new GlobalUbo().SizeOf;
        var alignment = vulkan.Device.GetProperties().Limits.MinUniformBufferOffsetAlignment;
        pool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device)
            .SetMaxSets((uint)(slots * Capacity))
            .AddPoolSize(DescriptorType.UniformBuffer, (uint)(slots * Capacity))
            .AddPoolSize(DescriptorType.StorageBuffer, (uint)(slots * Capacity))
            .Build();
        buffers = new Buffer[slots];
        sets = new DescriptorSet[slots][];
        for (var s = 0; s < slots; s++)
        {
            var buffer = new Buffer(vulkan, size, Capacity, BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, alignment);
            _ = buffer.Map();
            buffers[s] = buffer;
            sets[s] = new DescriptorSet[Capacity];
            for (var i = 0; i < Capacity; i++)
            {
                if (!new DescriptorSetWriter(vulkan.Vk, vulkan.Device, globalLayout)
                        .WriteBuffer(0, buffer.DescriptorInfo(size, (ulong)i * buffer.AlignmentSize))
                        .Build(pool, globalLayout.GetDescriptorSetLayout(), ref sets[s][i]))
                {
                    throw new VulkanException("View uniform descriptor allocation failed.");
                }
            }
        }
    }

    /// <summary>Forgets the slot's views of an earlier frame.</summary>
    public void Begin(int frameSlot)
    {
        slot = frameSlot;
        count = 0;
    }

    /// <summary>Writes one view's copy of <paramref name="frame"/> and returns the set that binds it.</summary>
    public DescriptorSet Add(in SceneView view, GlobalUbo frame)
    {
        if (count == Capacity)
        {
            throw new InvalidOperationException($"A frame holds at most {Capacity} views.");
        }

        var buffer = buffers[slot];
        var destination = buffer.AsSpan<byte>()[(count * (int)buffer.AlignmentSize)..];
        frame.AsBytes().CopyTo(destination);
        var projection = view.Projection;
        var matrix = view.View;
        var front = new Vector4(view.Front, 0f);
        MemoryMarshal.Write(destination, in projection);
        MemoryMarshal.Write(destination[64..], in matrix);
        MemoryMarshal.Write(destination[128..], in front);
        return sets[slot][count++];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pool.Dispose();
        foreach (var buffer in buffers)
        {
            buffer.Dispose();
        }
    }
}
