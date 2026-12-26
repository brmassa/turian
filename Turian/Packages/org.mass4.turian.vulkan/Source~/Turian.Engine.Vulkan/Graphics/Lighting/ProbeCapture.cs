namespace Turian.Engine.Core;

/// <summary>Draws one face of a probe: the scene with the capture lighting set, then the sky behind it.</summary>
static class ProbeCapture
{
    /// <summary>The near plane of every capture.</summary>
    public const float Near = 0.05f;

    /// <summary>The far plane of every capture.</summary>
    public const float Far = 500f;

    /// <summary>Renders a face into the given layer views, which are in their attachment layouts.</summary>
    public static void Face(SceneFrame frame, Vk vk, Vector3 position, int face, uint size, ImageView color,
        ImageView depth, EnvironmentSky sky, float intensity)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        var extent = new Extent2D(size, size);
        var view = new SceneView(CubeFaces.View(position, face), CubeFaces.Projection(Near, Far), position,
            CubeFaces.Forward(face), new Rect2D(default, extent), minPixels: 1f);
        var global = frame.Views.Add(view, frame.Ubo);
        DynamicRendering.Begin(vk, commandBuffer, extent, color, depth);
        frame.Standard.RecordView(commandBuffer, frame.Slot, view, ScenePass.Capture, global,
            frame.Lighting.Capture(frame.Slot));
        sky.Record(commandBuffer, ScenePass.Capture, view.View * view.Projection, intensity);
        vk.CmdEndRendering(commandBuffer);
    }

    /// <summary>Moves the attachments of a capture to their attachment layouts.</summary>
    public static void Attach(CommandBuffer commandBuffer, GpuImage color, GpuImage depth)
    {
        color.Transition(commandBuffer, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        depth.Transition(commandBuffer, ImageLayout.DepthStencilAttachmentOptimal,
            PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
            AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.DepthStencilAttachmentWriteBit);
    }
}
