namespace Turian.Engine.Core;

/// <summary>
/// A device-local image with its memory, views and current layout. Every access goes through <see cref="Transition"/>,
/// which orders it after the previous one, in submission order.
/// </summary>
sealed unsafe class GpuImage : IDisposable
{
    readonly Vulkan vulkan;
    readonly Vk vk;
    readonly DeviceMemory memory;
    readonly ImageAspectFlags aspect;
    readonly Dictionary<(ImageViewType Type, uint Layer, uint Mip), ImageView> views = [];
    ImageLayout layout = ImageLayout.Undefined;
    PipelineStageFlags2 lastStage = PipelineStageFlags2.None;
    AccessFlags2 lastAccess = AccessFlags2.None;

    /// <summary>The image handle.</summary>
    public Image Image { get; }

    /// <summary>The view of every mip and layer, of the type given at creation.</summary>
    public ImageView View { get; }

    /// <summary>The pixel format.</summary>
    public Format Format { get; }

    /// <summary>The size of mip 0.</summary>
    public Extent2D Extent { get; }

    /// <summary>The array layers.</summary>
    public uint Layers { get; }

    /// <summary>The mip levels.</summary>
    public uint Mips { get; }

    /// <summary>Creates the image in the undefined layout.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="extent">The size of mip 0.</param>
    /// <param name="format">The pixel format; depth formats get depth views.</param>
    /// <param name="usage">Every way the image will be used.</param>
    /// <param name="viewType">The type of <see cref="View"/>; cube types make the image cube compatible.</param>
    /// <param name="layers">The array layers, six per cube.</param>
    /// <param name="mips">The mip levels.</param>
    /// <param name="samples">The samples per pixel.</param>
    public GpuImage(Vulkan vulkan, Extent2D extent, Format format, ImageUsageFlags usage,
        ImageViewType viewType = ImageViewType.Type2D, uint layers = 1, uint mips = 1,
        SampleCountFlags samples = SampleCountFlags.Count1Bit)
    {
        this.vulkan = vulkan;
        vk = vulkan.Vk;
        Extent = extent;
        Format = format;
        Layers = layers;
        Mips = mips;
        aspect = format is Format.D16Unorm or Format.D32Sfloat or Format.D32SfloatS8Uint or Format.D24UnormS8Uint
            ? ImageAspectFlags.DepthBit
            : ImageAspectFlags.ColorBit;
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            Flags = viewType is ImageViewType.TypeCube or ImageViewType.TypeCubeArray
                ? ImageCreateFlags.CreateCubeCompatibleBit
                : 0,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(extent.Width, extent.Height, 1),
            MipLevels = mips,
            ArrayLayers = layers,
            Format = format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = usage,
            Samples = samples,
            SharingMode = SharingMode.Exclusive,
        };
        var device = vulkan.Device;
        if (vk.CreateImage(device.VkDevice, in info, null, out var image) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create an image.");
        }

        Image = image;
        vk.GetImageMemoryRequirements(device.VkDevice, image, out var requirements);
        var allocation = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = requirements.Size,
            MemoryTypeIndex = device.FindMemoryType(requirements.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit),
        };
        if (vk.AllocateMemory(device.VkDevice, in allocation, null, out memory) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to allocate image memory.");
        }

        _ = vk.BindImageMemory(device.VkDevice, image, memory, 0);
        View = CreateView(viewType, 0, layers, 0, mips);
    }

    /// <summary>The 2D view of one mip of one layer, to render into.</summary>
    public ImageView LayerView(uint layer, uint mip = 0) => Cached(ImageViewType.Type2D, layer, 1, mip);

    /// <summary>The array view of every layer of one mip, for compute shaders to write.</summary>
    public ImageView MipView(uint mip) => Cached(ImageViewType.Type2DArray, 0, Layers, mip);

    /// <summary>Records the barrier that moves the whole image to <paramref name="next"/> for the given access.</summary>
    public void Transition(CommandBuffer commandBuffer, ImageLayout next, PipelineStageFlags2 stage,
        AccessFlags2 access)
    {
        // A barrier on a combined depth-stencil image covers both aspects, while its views only see depth.
        var aspects = Format is Format.D32SfloatS8Uint or Format.D24UnormS8Uint
            ? aspect | ImageAspectFlags.StencilBit
            : aspect;
        Barrier(vk, commandBuffer, Image, aspects, (layout, lastStage, lastAccess), (next, stage, access));
        (layout, lastStage, lastAccess) = (next, stage, access);
    }

    /// <summary>Fills every mip and layer with a colour, or a depth image with <paramref name="color"/>'s red.</summary>
    public void Clear(CommandBuffer commandBuffer, ClearColorValue color)
    {
        Transition(commandBuffer, ImageLayout.TransferDstOptimal, PipelineStageFlags2.ClearBit,
            AccessFlags2.TransferWriteBit);
        var range = new ImageSubresourceRange(aspect, 0, Mips, 0, Layers);
        if (aspect == ImageAspectFlags.DepthBit)
        {
            var depth = new ClearDepthStencilValue(color.Float32_0, 0);
            vk.CmdClearDepthStencilImage(commandBuffer, Image, ImageLayout.TransferDstOptimal, in depth, 1, in range);
        }
        else
        {
            vk.CmdClearColorImage(commandBuffer, Image, ImageLayout.TransferDstOptimal, in color, 1, in range);
        }
    }

    /// <summary>A synchronization2 barrier on every mip and layer of an image.</summary>
    public static void Barrier(Vk vk, CommandBuffer commandBuffer, Image image, ImageAspectFlags aspect,
        (ImageLayout Layout, PipelineStageFlags2 Stage, AccessFlags2 Access) from,
        (ImageLayout Layout, PipelineStageFlags2 Stage, AccessFlags2 Access) to)
    {
        var barrier = new ImageMemoryBarrier2
        {
            SType = StructureType.ImageMemoryBarrier2,
            SrcStageMask = from.Stage,
            SrcAccessMask = from.Access,
            DstStageMask = to.Stage,
            DstAccessMask = to.Access,
            OldLayout = from.Layout,
            NewLayout = to.Layout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(aspect, 0, Vk.RemainingMipLevels, 0, Vk.RemainingArrayLayers),
        };
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo,
            ImageMemoryBarrierCount = 1,
            PImageMemoryBarriers = &barrier,
        };
        vk.CmdPipelineBarrier2(commandBuffer, &dependency);
    }

    /// <summary>Destroys the views, image and memory; the caller ensures the GPU is done with them.</summary>
    public void Dispose()
    {
        var device = vulkan.Device.VkDevice;
        foreach (var view in views.Values)
        {
            vk.DestroyImageView(device, view, null);
        }

        views.Clear();
        vk.DestroyImageView(device, View, null);
        vk.DestroyImage(device, Image, null);
        vk.FreeMemory(device, memory, null);
    }

    ImageView Cached(ImageViewType type, uint layer, uint layers, uint mip)
    {
        if (!views.TryGetValue((type, layer, mip), out var view))
        {
            views[(type, layer, mip)] = view = CreateView(type, layer, layers, mip, 1);
        }

        return view;
    }

    ImageView CreateView(ImageViewType type, uint layer, uint layers, uint mip, uint mips)
    {
        var info = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = Image,
            ViewType = type,
            Format = Format,
            SubresourceRange = new ImageSubresourceRange(aspect, mip, mips, layer, layers),
        };
        if (vk.CreateImageView(vulkan.Device.VkDevice, in info, null, out var view) != Result.Success)
        {
            throw new VulkanException("Vulkan: failed to create an image view.");
        }

        return view;
    }
}
