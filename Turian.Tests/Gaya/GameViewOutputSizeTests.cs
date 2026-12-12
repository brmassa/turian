namespace Turian.Tests;

/// <summary>The readback size follows the displayed size, and Low Pixel Density halves only the render size.</summary>
public sealed class GameViewOutputSizeTests
{
    /// <summary>A 4K preset fitted to a small panel renders at 4K but reads back at the displayed size.</summary>
    [Fact]
    public void FourKFitReadsBackAtTheDisplayedSize()
    {
        var frame = GameViewport.Fit(new GameViewSettings { PresetId = "res-3840x2160" }, new Vector2(800f, 429f), 0f);
        var (width, height) = GameViewport.OutputSizeFor(frame);

        Assert.Equal(new Int2(3840, 2160), frame.RenderSize);
        Assert.Equal((uint)MathF.Ceiling(frame.Display.W), width);
        Assert.Equal((uint)MathF.Ceiling(frame.Display.H), height);
        Assert.True(width < 3840 && height < 2160);
        TestContext.Current.SendDiagnosticMessage("4K fit in 800x429: render {0}, display {1}x{2}, output {3}x{4}",
            frame.RenderSize, frame.Display.W, frame.Display.H, width, height);
    }

    /// <summary>Low Pixel Density halves the render size and keeps the display rectangle.</summary>
    [Fact]
    public void LowPixelDensityHalvesTheRenderSizeAndKeepsTheDisplay()
    {
        var panel = new Vector2(500f, 700f);
        var normal = GameViewport.Fit(new GameViewSettings { PresetId = "phone-notch" }, panel, 6f);
        var low = GameViewport.Fit(new GameViewSettings { PresetId = "phone-notch", LowPixelDensity = true }, panel, 6f);

        Assert.Equal(new Int2(1170, 2532), normal.RenderSize);
        Assert.Equal(new Int2(585, 1266), low.RenderSize);
        Assert.Equal(normal.Display, low.Display);
        var (width, height) = GameViewport.OutputSizeFor(low);
        Assert.Equal((uint)MathF.Ceiling(low.Display.W), width);
        Assert.Equal((uint)MathF.Ceiling(low.Display.H), height);
    }
}
