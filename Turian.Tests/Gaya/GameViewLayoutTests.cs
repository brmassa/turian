namespace Turian.Tests;

/// <summary>Checks Game view preset lookup and how presets fit into the panel.</summary>
public sealed class GameViewLayoutTests
{
    const float Tolerance = 0.01f;

    /// <summary>Unknown or missing ids fall back to Free; known ids resolve.</summary>
    [Fact]
    public void FindFallsBackToFree()
    {
        Assert.Same(GameViewPresets.Free, GameViewPresets.Find(null));
        Assert.Same(GameViewPresets.Free, GameViewPresets.Find("nope"));
        Assert.Equal(GameViewPresetKind.Device, GameViewPresets.Find("phone-notch").Kind);
        Assert.Equal(GameViewPresets.BuiltIn.Count, GameViewPresets.BuiltIn.Select(static p => p.Id).Distinct().Count());
    }

    /// <summary>Free renders at the panel size and fills it.</summary>
    [Fact]
    public void FreeFillsPanel()
    {
        var frame = GameViewLayout.Compute(new Vector2(800.7f, 600.2f), GameViewPresets.Free, true, 2f);
        Assert.Equal(new Int2(800, 600), frame.RenderSize);
        Assert.Equal(800.7f, frame.Display.W, Tolerance);
        Assert.Equal(0f, frame.Display.X, Tolerance);
        Assert.Equal(1f, frame.Scale, Tolerance);
        Assert.Equal(default, frame.SafeArea);
    }

    /// <summary>Aspect takes the largest centered rectangle and ignores rotation.</summary>
    [Fact]
    public void AspectFitsLargestCenteredRectangle()
    {
        var preset = GameViewPresets.Find("aspect-16-9");
        var frame = GameViewLayout.Compute(new Vector2(800, 800), preset, true, null);
        Assert.False(GameViewLayout.CanRotate(preset));
        Assert.Equal(new Int2(800, 450), frame.RenderSize);
        Assert.Equal(175f, frame.Display.Y, Tolerance);
        var tall = GameViewLayout.Compute(new Vector2(300, 900), GameViewPresets.Find("aspect-4-3"), false, null);
        Assert.Equal(new Int2(300, 225), tall.RenderSize);
    }

    /// <summary>Resolution scales to fit and centers.</summary>
    [Fact]
    public void ResolutionFitsPanel()
    {
        var frame = GameViewLayout.Compute(new Vector2(960, 800), GameViewPresets.Find("res-1920x1080"), false, null);
        Assert.Equal(new Int2(1920, 1080), frame.RenderSize);
        Assert.Equal(0.5f, frame.Scale, Tolerance);
        Assert.Equal(540f, frame.Display.H, Tolerance);
        Assert.Equal(130f, frame.Display.Y, Tolerance);
    }

    /// <summary>Explicit scale is clamped; a display larger than the panel gets a negative offset.</summary>
    [Fact]
    public void ExplicitScaleClampsAndCenters()
    {
        var preset = GameViewPresets.Find("res-1280x720");
        var big = GameViewLayout.Compute(new Vector2(1000, 500), preset, false, 100f);
        Assert.Equal(GameViewLayout.MaxScale, big.Scale, Tolerance);
        Assert.Equal(5120f, big.Display.W, Tolerance);
        Assert.Equal((1000f - 5120f) / 2f, big.Display.X, Tolerance);
        var small = GameViewLayout.Compute(new Vector2(1000, 500), preset, false, 0.001f);
        Assert.Equal(GameViewLayout.MinScale, small.Scale, Tolerance);
    }

    /// <summary>Rotation swaps the size and turns the insets 90 degrees clockwise.</summary>
    [Fact]
    public void RotationSwapsSizeAndInsets()
    {
        var preset = GameViewPresets.Find("phone-notch");
        Assert.True(GameViewLayout.CanRotate(preset));
        var frame = GameViewLayout.Compute(new Vector2(1000, 1000), preset, true, null);
        Assert.Equal(new Int2(2532, 1170), frame.RenderSize);
        Assert.Equal(new SafeAreaInsets(102, 0, 141, 0), frame.SafeArea);
        var portrait = GameViewLayout.Compute(new Vector2(1000, 1000), preset, false, null);
        Assert.Equal(new SafeAreaInsets(0, 141, 0, 102), portrait.SafeArea);
        var handheld = GameViewLayout.Compute(new Vector2(1000, 1000), GameViewPresets.Find("handheld-16-10"), true, 1f);
        Assert.Equal(new Int2(1280, 800), handheld.RenderSize);
    }

    /// <summary>Panel points map to render pixels at the corners and the center.</summary>
    [Fact]
    public void ToRenderMapsCornersAndCenter()
    {
        var frame = GameViewLayout.Compute(new Vector2(960, 800), GameViewPresets.Find("res-1920x1080"), false, null);
        var origin = frame.ToRender(new Vector2(frame.Display.X, frame.Display.Y));
        Assert.Equal(0f, origin.X, Tolerance);
        Assert.Equal(0f, origin.Y, Tolerance);
        var corner = frame.ToRender(new Vector2(frame.Display.X + frame.Display.W, frame.Display.Y + frame.Display.H));
        Assert.Equal(1920f, corner.X, Tolerance);
        Assert.Equal(1080f, corner.Y, Tolerance);
        var center = frame.ToRender(new Vector2(480, 400));
        Assert.Equal(960f, center.X, Tolerance);
        Assert.Equal(540f, center.Y, Tolerance);
    }

    /// <summary>A 0x0 panel is clamped to 1x1 and never yields a zero render size.</summary>
    [Fact]
    public void DegeneratePanelStaysValid()
    {
        foreach (var preset in GameViewPresets.BuiltIn)
        {
            var frame = GameViewLayout.Compute(Vector2.Zero, preset, true, null);
            Assert.True(frame.RenderSize.X >= 1 && frame.RenderSize.Y >= 1);
            Assert.True(frame.Display.W > 0f && frame.Display.H > 0f);
        }
    }
}
