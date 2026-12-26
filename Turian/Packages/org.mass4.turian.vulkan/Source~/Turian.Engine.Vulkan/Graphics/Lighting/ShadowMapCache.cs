namespace Turian.Engine.Core;

/// <summary>
/// The shadow map arrays of one kind, one per size in use, so lights or views of different sizes can take turns without
/// reallocating. A size nothing has asked for in a while is freed.
/// </summary>
sealed class ShadowMapCache(Vulkan vulkan, LightingSet lighting, ImageViewType type) : IDisposable
{
    const long IdleFrames = 120;

    // Indexed by the power of two of the size.
    readonly GpuImage?[] images = new GpuImage?[32];
    readonly long[] lastUsed = new long[32];
    long frame;

    /// <summary>A square depth array of at least <paramref name="layers"/> layers; it grows and never shrinks.</summary>
    public GpuImage Get(uint size, uint layers)
    {
        var index = BitOperations.Log2(size);
        lastUsed[index] = frame;
        if (images[index] is { } image && image.Extent.Width == size && image.Layers >= layers)
        {
            return image;
        }

        Release(index);
        return images[index] = new GpuImage(vulkan, new Extent2D(size, size), ScenePasses.ShadowFormat,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit, type, layers);
    }

    /// <summary>Ends a frame, freeing the sizes that have been idle.</summary>
    public void Trim()
    {
        frame++;
        for (var i = 0; i < images.Length; i++)
        {
            if (frame - lastUsed[i] > IdleFrames)
            {
                Release(i);
            }
        }
    }

    /// <summary>Frees every size, waiting for the device first.</summary>
    public void Clear()
    {
        for (var i = 0; i < images.Length; i++)
        {
            Release(i);
        }
    }

    /// <summary>Destroys the images; the caller ensures the GPU is done with them.</summary>
    public void Dispose()
    {
        foreach (var image in images)
        {
            image?.Dispose();
        }
    }

    void Release(int index)
    {
        if (images[index] is not { } image)
        {
            return;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        image.Dispose();
        images[index] = null;
        lighting.Invalidate();
    }
}
