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
        var frame = GameViewLayout.Compute(new Vector2(800.7f, 600.2f), GameViewPresets.Free, GameViewOrientation.LandscapeRight, 2f);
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
        var frame = GameViewLayout.Compute(new Vector2(800, 800), preset, GameViewOrientation.LandscapeRight, null);
        Assert.False(GameViewLayout.CanRotate(preset));
        Assert.Equal(new Int2(800, 450), frame.RenderSize);
        Assert.Equal(175f, frame.Display.Y, Tolerance);
        var tall = GameViewLayout.Compute(new Vector2(300, 900), GameViewPresets.Find("aspect-4-3"), GameViewOrientation.Portrait, null);
        Assert.Equal(new Int2(300, 225), tall.RenderSize);
    }

    /// <summary>Resolution scales to fit and centers.</summary>
    [Fact]
    public void ResolutionFitsPanel()
    {
        var frame = GameViewLayout.Compute(new Vector2(960, 800), GameViewPresets.Find("res-1920x1080"), GameViewOrientation.Portrait, null);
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
        var big = GameViewLayout.Compute(new Vector2(1000, 500), preset, GameViewOrientation.Portrait, 100f);
        Assert.Equal(GameViewLayout.MaxScale, big.Scale, Tolerance);
        Assert.Equal(5120f, big.Display.W, Tolerance);
        Assert.Equal((1000f - 5120f) / 2f, big.Display.X, Tolerance);
        var small = GameViewLayout.Compute(new Vector2(1000, 500), preset, GameViewOrientation.Portrait, 0.001f);
        Assert.Equal(GameViewLayout.MinScale, small.Scale, Tolerance);
    }

    /// <summary>Rotation swaps the size and uses the landscape insets, or turns the portrait ones 90 degrees.</summary>
    [Fact]
    public void RotationSwapsSizeAndInsets()
    {
        var preset = GameViewPresets.Find("phone-notch");
        Assert.True(GameViewLayout.CanRotate(preset));
        var frame = GameViewLayout.Compute(new Vector2(1000, 1000), preset, GameViewOrientation.LandscapeRight, null);
        Assert.Equal(new Int2(2532, 1170), frame.RenderSize);
        Assert.Equal(new SafeAreaInsets(141, 0, 141, 63), frame.SafeArea);
        var turned = GameViewLayout.Compute(new Vector2(1000, 1000), preset with { LandscapeSafeArea = null }, GameViewOrientation.LandscapeRight, null);
        Assert.Equal(new SafeAreaInsets(102, 0, 141, 0), turned.SafeArea);
        var portrait = GameViewLayout.Compute(new Vector2(1000, 1000), preset, GameViewOrientation.Portrait, null);
        Assert.Equal(new SafeAreaInsets(0, 141, 0, 102), portrait.SafeArea);
        var handheld = GameViewLayout.Compute(new Vector2(1000, 1000), GameViewPresets.Find("handheld-16-10"), GameViewOrientation.LandscapeRight, 1f);
        Assert.Equal(new Int2(1280, 800), handheld.RenderSize);
    }

    /// <summary>The notch phone turns its insets and notch with each orientation; the landscape insets are mirrored for the left turn.</summary>
    [Theory]
    [InlineData(GameViewOrientation.Portrait, 1170, 2532, 0, 141, 0, 102, 271, 0, 628, 90)]
    [InlineData(GameViewOrientation.LandscapeRight, 2532, 1170, 141, 0, 141, 63, 2442, 271, 90, 628)]
    [InlineData(GameViewOrientation.LandscapeLeft, 2532, 1170, 141, 0, 141, 63, 0, 271, 90, 628)]
    [InlineData(GameViewOrientation.PortraitUpsideDown, 1170, 2532, 0, 102, 0, 141, 271, 2442, 628, 90)]
    public void NotchPhoneTurnsWithEveryOrientation(GameViewOrientation orientation, int width, int height,
        int left, int top, int right, int bottom, float x, float y, float w, float h)
    {
        var frame = GameViewLayout.Compute(new Vector2(1000, 1000), GameViewPresets.Find("phone-notch"), orientation, null);

        Assert.Equal(new Int2(width, height), frame.RenderSize);
        Assert.Equal(new SafeAreaInsets(left, top, right, bottom), frame.SafeArea);
        Assert.Equal(new GameViewCutout(x, y, w, h, 45), frame.Cutout);
        Assert.Equal(141f, frame.CornerRadius, Tolerance);
    }

    /// <summary>The punch-hole phone has asymmetric landscape insets, so each turn lands them on a different side.</summary>
    [Theory]
    [InlineData(GameViewOrientation.Portrait, 1080, 2400, 0, 110, 0, 48, 502, 17)]
    [InlineData(GameViewOrientation.LandscapeRight, 2400, 1080, 0, 0, 110, 48, 2307, 502)]
    [InlineData(GameViewOrientation.LandscapeLeft, 2400, 1080, 110, 0, 0, 48, 17, 502)]
    [InlineData(GameViewOrientation.PortraitUpsideDown, 1080, 2400, 0, 48, 0, 110, 502, 2307)]
    public void PunchHolePhoneTurnsWithEveryOrientation(GameViewOrientation orientation, int width, int height,
        int left, int top, int right, int bottom, float x, float y)
    {
        var frame = GameViewLayout.Compute(new Vector2(1000, 1000), GameViewPresets.Find("phone-punch"), orientation, null);

        Assert.Equal(new Int2(width, height), frame.RenderSize);
        Assert.Equal(new SafeAreaInsets(left, top, right, bottom), frame.SafeArea);
        Assert.Equal(new GameViewCutout(x, y, 76, 76, 38), frame.Cutout);
    }

    /// <summary>Without landscape insets a left turn turns the natural ones counter-clockwise.</summary>
    [Fact]
    public void LandscapeLeftTurnsTheNaturalInsetsCounterClockwise()
    {
        var preset = GameViewPresets.Find("phone-notch") with { LandscapeSafeArea = null };

        var frame = GameViewLayout.Compute(new Vector2(1000, 1000), preset, GameViewOrientation.LandscapeLeft, null);

        Assert.Equal(new SafeAreaInsets(141, 0, 102, 0), frame.SafeArea);
    }

    /// <summary>A Resolution has only two states: upside down reads as portrait and a left turn as a right turn.</summary>
    [Fact]
    public void ResolutionPresetCollapsesToTwoOrientations()
    {
        var preset = GameViewPresets.Find("res-1920x1080");
        var panel = new Vector2(960, 800);

        Assert.Equal(GameViewLayout.Compute(panel, preset, GameViewOrientation.Portrait, null),
            GameViewLayout.Compute(panel, preset, GameViewOrientation.PortraitUpsideDown, null));
        Assert.Equal(GameViewLayout.Compute(panel, preset, GameViewOrientation.LandscapeRight, null),
            GameViewLayout.Compute(panel, preset, GameViewOrientation.LandscapeLeft, null));
        Assert.Equal(new Int2(1080, 1920),
            GameViewLayout.Compute(panel, preset, GameViewOrientation.LandscapeLeft, null).RenderSize);
    }

    /// <summary>The button turns a device clockwise through all four, and a resolution between its two shapes.</summary>
    [Fact]
    public void NextOrientationTurnsClockwise()
    {
        var device = GameViewPresets.Find("phone-notch");
        var turns = new List<GameViewOrientation> { GameViewOrientation.Portrait };
        for (var i = 0; i < 4; i++)
        {
            turns.Add(GameViewLayout.NextOrientation(device, turns[^1]));
        }

        Assert.Equal([GameViewOrientation.Portrait, GameViewOrientation.LandscapeRight,
            GameViewOrientation.PortraitUpsideDown, GameViewOrientation.LandscapeLeft, GameViewOrientation.Portrait], turns);
        var resolution = GameViewPresets.Find("res-1920x1080");
        Assert.Equal(GameViewOrientation.LandscapeRight,
            GameViewLayout.NextOrientation(resolution, GameViewOrientation.PortraitUpsideDown));
        Assert.Equal(GameViewOrientation.Portrait,
            GameViewLayout.NextOrientation(resolution, GameViewOrientation.LandscapeLeft));
    }

    /// <summary>A device is named by its orientation, a resolution by the shape it renders.</summary>
    [Fact]
    public void OrientationNamesFollowThePresetKind()
    {
        var device = GameViewPresets.Find("phone-notch");
        var resolution = GameViewPresets.Find("res-1920x1080");

        Assert.Equal("Landscape Left", GameViewLayout.OrientationName(device, GameViewOrientation.LandscapeLeft));
        Assert.Equal("Portrait Upside Down", GameViewLayout.OrientationName(device, GameViewOrientation.PortraitUpsideDown));
        Assert.Equal("Landscape", GameViewLayout.OrientationName(resolution, GameViewOrientation.Portrait));
        Assert.Equal("Portrait", GameViewLayout.OrientationName(resolution, GameViewOrientation.LandscapeLeft));
    }

    /// <summary>Panel points map to render pixels at the corners and the center.</summary>
    [Fact]
    public void ToRenderMapsCornersAndCenter()
    {
        var frame = GameViewLayout.Compute(new Vector2(960, 800), GameViewPresets.Find("res-1920x1080"), GameViewOrientation.Portrait, null);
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
            var frame = GameViewLayout.Compute(Vector2.Zero, preset, GameViewOrientation.LandscapeRight, null);
            Assert.True(frame.RenderSize.X >= 1 && frame.RenderSize.Y >= 1);
            Assert.True(frame.Display.W > 0f && frame.Display.H > 0f);
        }
    }
}
