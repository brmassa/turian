namespace Gaya.Plugin.Turian;

/// <summary>
/// The output half of <see cref="GameViewport"/>: reads the game back at the size it is displayed at instead of the
/// render size, so a panel smaller than the render target copies fewer pixels.
/// </summary>
sealed partial class GameViewport
{
    SceneViewerService? outputService;
    (uint Width, uint Height) outputSize;
    (uint Width, uint Height)? childPresent;

    /// <summary>The size in pixels the display covers, never above the render size.</summary>
    /// <param name="frame">The fitted target.</param>
    internal static (uint Width, uint Height) OutputSizeFor(GameViewFrame frame)
    {
        var width = Math.Clamp((int)MathF.Ceiling(frame.Display.W), 1, Math.Max(frame.RenderSize.X, 1));
        var height = Math.Clamp((int)MathF.Ceiling(frame.Display.H), 1, Math.Max(frame.RenderSize.Y, 1));
        return ((uint)width, (uint)height);
    }

    /// <summary>Applies the display size to the in-process renderer when it changed and sizes the pixel buffer to it.</summary>
    void SyncOutputSize()
    {
        var wanted = OutputSizeFor(viewFrame);
        if (!ReferenceEquals(outputService, service) || outputSize != wanted)
        {
            service!.SetOutputSize(wanted.Width, wanted.Height);
            outputService = service;
            outputSize = wanted;
        }

        var bytes = (int)(service!.OutputWidth * service.OutputHeight * 4);
        if (pixels.Length != bytes)
        {
            pixels = new byte[bytes];
        }
    }

    /// <summary>Asks the child to scale its frames to the display size whenever that size changes during a session.</summary>
    void SyncChildPresent(StudioPlayProcessSession session)
    {
        var size = OutputSizeFor(viewFrame);
        if (!session.IsReady || childPresent == size)
        {
            return;
        }

        childPresent = size;
        _ = session.PresentSizeAsync(size.Width, size.Height);
    }

    /// <summary>
    /// Wraps the read-back pixels as an image for this frame. The copy is what makes the buffer safe
    /// to overwrite on the next one; the GPU-shared path is the follow-up to this.
    /// </summary>
    static SKImage? Snapshot(byte[] buffer, uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return null;
        }

        var info = new SKImageInfo((int)width, (int)height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), info.RowBytes);
            return SKImage.FromPixelCopy(pixmap);
        }
        finally
        {
            handle.Free();
        }
    }
}
