namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws a device preset's screen: the game image clipped to the screen's rounded corners, with the camera cutout
/// painted over it. Guinevere has no rounded image clip, so this draws straight onto the canvas.
/// </summary>
sealed class GameDeviceScreenDrawing : IDrawable, IDisposable
{
    readonly SKPaint imagePaint = new() { IsAntialias = true };
    readonly SKPaint cutoutPaint = new() { IsAntialias = true, Color = SKColors.Black };
    SKImage? image;
    SKRect screen;
    float radius;
    SKRect? cutout;
    float cutoutRadius;

    /// <inheritdoc />
    public SKPaint Paint => imagePaint;

    /// <summary>
    /// The screen's corner radius and the cutout rectangle in panel pixels, from the frame's render-pixel values.
    /// </summary>
    /// <param name="frame">The fitted target.</param>
    /// <param name="screen">The display rectangle in the same space the result is returned in.</param>
    /// <param name="showCutout">Whether the cutout is drawn.</param>
    public static (float Radius, SKRect? Cutout, float CutoutRadius) Geometry(GameViewFrame frame, Rect screen,
        bool showCutout)
    {
        var scale = frame.RenderSize.X > 0 ? screen.W / frame.RenderSize.X : 1f;
        if (!showCutout || frame.Cutout is not { } c)
        {
            return (frame.CornerRadius * scale, null, 0f);
        }

        var left = screen.X + c.X * scale;
        var top = screen.Y + c.Y * scale;
        return (frame.CornerRadius * scale, new SKRect(left, top, left + c.Width * scale, top + c.Height * scale),
            c.Radius * scale);
    }

    /// <summary>Sets what the next draw paints; the image is borrowed and must outlive that draw.</summary>
    public void Set(SKImage? image, Rect screen, float radius, SKRect? cutout, float cutoutRadius)
    {
        this.image = image;
        this.screen = new SKRect(screen.X, screen.Y, screen.X + screen.W, screen.Y + screen.H);
        this.radius = radius;
        this.cutout = cutout;
        this.cutoutRadius = cutoutRadius;
    }

    /// <inheritdoc />
    public void Render(Gui gui, LayoutNode node, SKCanvas canvas)
    {
        if (image is null)
        {
            return;
        }

        canvas.Save();
        using (var clip = new SKRoundRect(screen, radius, radius))
        {
            canvas.ClipRoundRect(clip, SKClipOperation.Intersect, true);
        }

        canvas.DrawImage(image, screen, new SKSamplingOptions(SKFilterMode.Linear), imagePaint);
        canvas.Restore();
        if (cutout is { } hole)
        {
            canvas.DrawRoundRect(hole, cutoutRadius, cutoutRadius, cutoutPaint);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        imagePaint.Dispose();
        cutoutPaint.Dispose();
    }
}
