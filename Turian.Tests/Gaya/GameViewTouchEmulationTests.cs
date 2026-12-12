using EnginePhase = Turian.Engine.Core.TouchPhase;

namespace Turian.Tests;

/// <summary>Mouse-to-touch emulation, the display-sized readback and the device screen geometry.</summary>
public sealed class GameViewTouchEmulationTests
{
    const float Tolerance = 1e-3f;

    /// <summary>Press, drag and release give began, moved and ended at mapped render coordinates, and no mouse input.</summary>
    [Fact]
    public void PressDragReleaseBecomesTouchAtMappedPosition()
    {
        var settings = new GameViewSettings { PresetId = "phone-punch" };
        var frame = GameViewport.Fit(settings, new Vector2(540f, 1200f), 0f);
        var input = new BufferedInputSource { TouchEmulatesMouse = false };
        var sink = new BufferedPlayInputSink(input);
        var finger = new MouseTouchEmulation();
        var start = new Vector2(frame.Display.X + 54f, frame.Display.Y + 120f);

        Assert.True(GameViewport.TryMapPointer(frame, start, out var begin));
        finger.Update(sink, true, true, begin);
        var touch = Assert.Single(input.Touches);
        Assert.Equal(MouseTouchEmulation.FingerId, touch.Id);
        Assert.Equal(EnginePhase.Began, touch.Phase);
        Assert.Equal(108f, touch.Position.X, Tolerance);
        Assert.Equal(240f, touch.Position.Y, Tolerance);

        input.NewFrame();
        _ = GameViewport.TryMapPointer(frame, start + new Vector2(10f, 0f), out var moved);
        finger.Update(sink, true, false, moved);
        Assert.Equal(EnginePhase.Moved, Assert.Single(input.Touches).Phase);
        Assert.Equal(128f, input.Touches[0].Position.X, Tolerance);

        finger.Update(sink, false, false, moved);
        Assert.Equal(EnginePhase.Ended, Assert.Single(input.Touches).Phase);
        Assert.False(finger.IsDown);
        Assert.False(input.IsMouseButtonDown(SilkMouseButton.Left));
    }

    /// <summary>A press that starts outside the display does nothing, and releasing the emulation lifts a held finger.</summary>
    [Fact]
    public void PressOutsideIsIgnoredAndReleaseLiftsTheFinger()
    {
        var input = new BufferedInputSource { TouchEmulatesMouse = false };
        var sink = new BufferedPlayInputSink(input);
        var finger = new MouseTouchEmulation();

        finger.Update(sink, true, false, new Vector2(5f, 5f));
        Assert.Empty(input.Touches);

        finger.Update(sink, false, true, new Vector2(5f, 5f));
        finger.Update(sink, true, true, new Vector2(5f, 5f));
        input.NewFrame();
        finger.Release(sink);
        Assert.Equal(EnginePhase.Ended, Assert.Single(input.Touches).Phase);
    }

    /// <summary>The readback is the display rounded up, never above the render size.</summary>
    [Fact]
    public void OutputSizeFollowsTheDisplayAndClampsToTheRenderSize()
    {
        var fit = GameViewport.Fit(new GameViewSettings { PresetId = "phone-punch" }, new Vector2(540f, 1200f), 0f);
        Assert.Equal(((uint)540, (uint)1200), GameViewport.OutputSizeFor(fit));

        var free = GameViewport.Fit(new GameViewSettings(), new Vector2(800.4f, 600.6f), 0f);
        Assert.Equal(((uint)800, (uint)600), GameViewport.OutputSizeFor(free));

        var big = GameViewport.Fit(new GameViewSettings { PresetId = "phone-punch", FitToScreen = false, Scale = 2f },
            new Vector2(540f, 1200f), 0f);
        Assert.Equal(((uint)1080, (uint)2400), GameViewport.OutputSizeFor(big));
    }

    /// <summary>The screen corner radius and the cutout scale from render pixels to the display.</summary>
    [Fact]
    public void DeviceGeometryScalesCornerAndCutoutToTheDisplay()
    {
        var frame = new GameViewFrame(new Int2(1000, 2000), new Rect(0, 0, 500, 1000), default, 0.5f,
            new GameViewCutout(400f, 20f, 200f, 60f, 30f), 80f);
        var display = new Rect(10, 20, 500, 1000);

        var (radius, cutout, cutoutRadius) = GameDeviceScreenDrawing.Geometry(frame, display, true);
        Assert.Equal(40f, radius, Tolerance);
        Assert.Equal(210f, cutout!.Value.Left, Tolerance);
        Assert.Equal(30f, cutout.Value.Top, Tolerance);
        Assert.Equal(100f, cutout.Value.Width, Tolerance);
        Assert.Equal(15f, cutoutRadius, Tolerance);
        Assert.Null(GameDeviceScreenDrawing.Geometry(frame, display, false).Cutout);
    }

    /// <summary>The catalog serves the built-ins, finds ids and falls back to Free.</summary>
    [Fact]
    public void CatalogFindsPresetsAndFallsBackToFree()
    {
        var catalog = new GameViewPresetCatalog(null);

        Assert.Same(catalog.Presets, catalog.Presets);
        Assert.Equal("phone-punch", catalog.Find("phone-punch").Id);
        Assert.Equal("free", catalog.Find("missing").Id);
        Assert.Equal("free", catalog.Find(null).Id);
    }
}
