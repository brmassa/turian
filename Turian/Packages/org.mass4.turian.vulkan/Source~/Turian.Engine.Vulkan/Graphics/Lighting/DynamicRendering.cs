namespace Turian.Engine.Core;

/// <summary>Begins the dynamic-rendering passes of the lighting pipeline; end them with vkCmdEndRendering.</summary>
static unsafe class DynamicRendering
{
    /// <summary>
    /// Begins a pass that clears colour to transparent black and depth to the far plane, and covers the whole extent
    /// with its viewport. Attachments are in their attachment-optimal layouts.
    /// </summary>
    /// <param name="vk">The Vulkan API.</param>
    /// <param name="commandBuffer">The command buffer to record into.</param>
    /// <param name="extent">The size of the attachments.</param>
    /// <param name="color">The colour view, or default for a depth-only pass.</param>
    /// <param name="depth">The depth view, which is stored.</param>
    /// <param name="resolve">The single-sample view a multisampled colour resolves into, or default.</param>
    /// <param name="depthLoad">Whether depth is cleared, or kept from an earlier pass.</param>
    public static void Begin(Vk vk, CommandBuffer commandBuffer, Extent2D extent, ImageView color, ImageView depth,
        ImageView resolve = default, AttachmentLoadOp depthLoad = AttachmentLoadOp.Clear)
    {
        var colorAttachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = color,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            ResolveMode = resolve.Handle == 0 ? ResolveModeFlags.None : ResolveModeFlags.AverageBit,
            ResolveImageView = resolve,
            ResolveImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = resolve.Handle == 0 ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare,
        };
        var depthAttachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = depth,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = depthLoad,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1f, 0) },
        };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(new Offset2D(), extent),
            LayerCount = 1,
            ColorAttachmentCount = color.Handle == 0 ? 0u : 1u,
            PColorAttachments = &colorAttachment,
            PDepthAttachment = &depthAttachment,
        };
        vk.CmdBeginRendering(commandBuffer, &info);
        SetViewport(vk, commandBuffer, new Rect2D(new Offset2D(), extent));
    }

    /// <summary>Sets the viewport and scissor to <paramref name="area"/>.</summary>
    public static void SetViewport(Vk vk, CommandBuffer commandBuffer, Rect2D area)
    {
        var viewport = new Viewport(area.Offset.X, area.Offset.Y, area.Extent.Width, area.Extent.Height, 0f, 1f);
        vk.CmdSetViewport(commandBuffer, 0, 1, &viewport);
        vk.CmdSetScissor(commandBuffer, 0, 1, &area);
    }
}
