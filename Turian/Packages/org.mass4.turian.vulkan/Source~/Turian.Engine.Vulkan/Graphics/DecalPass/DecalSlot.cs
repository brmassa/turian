namespace Turian.Engine.Core;

/// <summary>
/// One frame slot's decal resources: the one-sample depth the scene resolves into, the descriptor that reads it, the box
/// vertices, and the framebuffers of the last targets. A slot is reused only after its frame's fence, so none of this is
/// in use by the GPU when it is replaced.
/// </summary>
sealed unsafe class DecalSlot(Vulkan vulkan) : IDisposable
{
    readonly Vk vk = vulkan.Vk;
    Image image;
    DeviceMemory memory;
    ImageView resolvedView;
    Format format;
    Extent2D extent;
    Framebuffer resolveFramebuffer;
    ulong resolveKey;
    // The HDR target takes turns between two images.
    readonly (ulong Key, Framebuffer Framebuffer)[] colorFramebuffers = new (ulong, Framebuffer)[2];
    int nextColorFramebuffer;

    /// <summary>The box corners of the decals in this slot, in world space, 36 per decal.</summary>
    public Buffer Vertices { get; } = CreateVertices(vulkan);

    DescriptorSet depthSet;

    /// <summary>The descriptor set that reads the resolved depth at set 1.</summary>
    public DescriptorSet DepthSet => depthSet;

    /// <summary>The one-sample depth view the decal shader reads.</summary>
    public ImageView ResolvedDepthView => resolvedView;

    /// <summary>
    /// Makes the resolved depth match the target's size and format, and points the depth descriptor at it. The image is
    /// created once per size and reused, so steady frames allocate nothing.
    /// </summary>
    public void Prepare(DecalTarget target, DescriptorSetLayout depthLayout, DescriptorPool pool)
    {
        if (resolvedView.Handle != 0 && extent.Width == target.Extent.Width && extent.Height == target.Extent.Height
            && format == target.DepthFormat)
        {
            return;
        }

        DestroyDepth();
        extent = target.Extent;
        format = target.DepthFormat;
        vulkan.Device.CreateImage2D(extent.Width, extent.Height, 1, format, ImageTiling.Optimal,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
            MemoryPropertyFlags.DeviceLocalBit, out image, out memory);
        var info = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.DepthBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1,
            },
        };
        if (vk.CreateImageView(vulkan.Device.VkDevice, &info, null, out resolvedView) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create the resolved decal depth view.");
        }

        if (depthSet.Handle == 0 && !pool.AllocateDescriptorSet(depthLayout.GetDescriptorSetLayout(), ref depthSet))
        {
            throw new VulkanException("Vulkan: failed to allocate the decal depth descriptor.");
        }

        var imageInfo = new DescriptorImageInfo
        {
            ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            ImageView = resolvedView,
        };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = depthSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &imageInfo,
        };
        vk.UpdateDescriptorSets(vulkan.Device.VkDevice, 1, &write, 0, null);
    }

    /// <summary>The framebuffer that resolves the scene's depth into this slot's image, reused while its views are unchanged.</summary>
    public Framebuffer ResolveFramebuffer(RenderPass pass, ImageView multisampled, Extent2D size)
    {
        var key = (pass.Handle * 31) ^ multisampled.Handle;
        if (resolveFramebuffer.Handle != 0 && resolveKey == key)
        {
            return resolveFramebuffer;
        }

        DestroyFramebuffer(ref resolveFramebuffer);
        resolveFramebuffer = CreateFramebuffer(pass, [multisampled, resolvedView], size);
        resolveKey = key;
        return resolveFramebuffer;
    }

    /// <summary>The framebuffer of the colour target the decals blend into, reused while the target is unchanged.</summary>
    public Framebuffer ColorFramebuffer(RenderPass pass, ImageView color, Extent2D size)
    {
        var key = (pass.Handle * 31) ^ color.Handle;
        foreach (var (cached, framebuffer) in colorFramebuffers)
        {
            if (framebuffer.Handle != 0 && cached == key)
            {
                return framebuffer;
            }
        }

        var index = nextColorFramebuffer;
        nextColorFramebuffer ^= 1;
        DestroyFramebuffer(ref colorFramebuffers[index].Framebuffer);
        colorFramebuffers[index] = (key, CreateFramebuffer(pass, [color], size));
        return colorFramebuffers[index].Framebuffer;
    }

    /// <summary>Destroys the cached framebuffers, which name views that are gone.</summary>
    public void InvalidateTargets()
    {
        DestroyFramebuffer(ref resolveFramebuffer);
        for (var i = 0; i < colorFramebuffers.Length; i++)
        {
            DestroyFramebuffer(ref colorFramebuffers[i].Framebuffer);
        }
    }

    /// <summary>Destroys the slot's image, framebuffers and vertex buffer.</summary>
    public void Dispose()
    {
        InvalidateTargets();
        DestroyDepth();
        Vertices.Dispose();
        GC.SuppressFinalize(this);
    }

    static Buffer CreateVertices(Vulkan vulkan)
    {
        var buffer = new Buffer(
            vulkan,
            (ulong)sizeof(Vector3),
            DecalPass.Capacity * 36,
            BufferUsageFlags.VertexBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _ = buffer.Map();
        return buffer;
    }

    void DestroyDepth()
    {
        if (resolvedView.Handle != 0)
        {
            vk.DestroyImageView(vulkan.Device.VkDevice, resolvedView, null);
            resolvedView = default;
        }

        if (image.Handle != 0)
        {
            vk.DestroyImage(vulkan.Device.VkDevice, image, null);
            vk.FreeMemory(vulkan.Device.VkDevice, memory, null);
            image = default;
            memory = default;
        }

        // The resolve framebuffer names the resolved view, so it goes with it.
        DestroyFramebuffer(ref resolveFramebuffer);
    }

    void DestroyFramebuffer(ref Framebuffer framebuffer)
    {
        if (framebuffer.Handle != 0)
        {
            vk.DestroyFramebuffer(vulkan.Device.VkDevice, framebuffer, null);
            framebuffer = default;
        }
    }

    Framebuffer CreateFramebuffer(RenderPass pass, ImageView[] views, Extent2D size)
    {
        fixed (ImageView* viewsPtr = views)
        {
            var info = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = pass,
                AttachmentCount = (uint)views.Length,
                PAttachments = viewsPtr,
                Width = size.Width,
                Height = size.Height,
                Layers = 1,
            };
            if (vk.CreateFramebuffer(vulkan.Device.VkDevice, &info, null, out var framebuffer) != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create a decal framebuffer.");
            }

            return framebuffer;
        }
    }
}
