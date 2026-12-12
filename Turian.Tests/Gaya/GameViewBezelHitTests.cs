namespace Turian.Tests;

/// <summary>With a device preset and its bezel, only the screen forwards the pointer to the game.</summary>
public sealed class GameViewBezelHitTests
{
    const float Tolerance = 1e-3f;
    const float Margin = 6f;

    /// <summary>A point on the bezel ring is not forwarded; the screen's corners and center map to render pixels.</summary>
    [Fact]
    public void BezelRingIsNotForwardedAndTheScreenMapsToRenderPixels()
    {
        var settings = new GameViewSettings { PresetId = "phone-notch", ShowDeviceFrame = true };
        var frame = GameViewport.Fit(settings, new Vector2(500f, 700f), Margin);
        var display = frame.Display;

        Assert.False(GameViewport.TryMapPointer(frame, new Vector2(display.X - Margin / 2f, display.Y + 50f), out _));
        Assert.False(GameViewport.TryMapPointer(frame, new Vector2(display.X + 50f, display.Y - Margin / 2f), out _));
        Assert.False(GameViewport.TryMapPointer(frame, new Vector2(display.X + display.W + 1f, display.Y + 50f), out _));

        Assert.True(GameViewport.TryMapPointer(frame, new Vector2(display.X, display.Y), out var origin));
        Assert.Equal(0f, origin.X, Tolerance);
        Assert.Equal(0f, origin.Y, Tolerance);

        var center = new Vector2(display.X + display.W / 2f, display.Y + display.H / 2f);
        Assert.True(GameViewport.TryMapPointer(frame, center, out var render));
        Assert.Equal(frame.RenderSize.X / 2f, render.X, 0.5f);
        Assert.Equal(frame.RenderSize.Y / 2f, render.Y, 0.5f);
    }
}
