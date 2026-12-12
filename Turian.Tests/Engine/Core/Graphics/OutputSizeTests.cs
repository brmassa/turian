namespace Turian.Tests;

/// <summary>Checks that the offscreen renderer scales the finished frame on the GPU before readback.</summary>
[Collection(SerialTests.Name)]
public sealed class OutputSizeTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    /// <summary>A smaller output size yields output-size pixels of the same color while the render size stays put.</summary>
    [Fact]
    public void OutputSizeDownscalesTheReadback()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), 1920, 1080)
        {
            ClearColor = new Vector4(1f, 0f, 0f, 1f),
        };
        viewer.SetOutputSize(480, 270);
        var pixels = new byte[480 * 270 * 4];
        viewer.Render(new Node(), 0.016);
        viewer.CopyPixels(pixels);

        Assert.Equal((1920u, 1080u), (viewer.Width, viewer.Height));
        Assert.Equal((480u, 270u), (viewer.OutputWidth, viewer.OutputHeight));
        var middle = (135 * 480 + 240) * 4;
        Assert.Equal(0, pixels[middle]);
        Assert.Equal(0, pixels[middle + 1]);
        Assert.Equal(255, pixels[middle + 2]);
        Assert.Equal(255, pixels[middle + 3]);
    }

    /// <summary>Oversized requests clamp to the render size and zero restores the unscaled readback.</summary>
    [Fact]
    public void OutputSizeClampsAndResets()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), 64, 32);
        viewer.SetOutputSize(640, 16);
        Assert.Equal((64u, 16u), (viewer.OutputWidth, viewer.OutputHeight));
        viewer.SetOutputSize(0, 0);
        Assert.Equal((64u, 32u), (viewer.OutputWidth, viewer.OutputHeight));
        viewer.SetOutputSize(32, 16);
        viewer.Resize(128, 64);
        Assert.Equal((32u, 16u), (viewer.OutputWidth, viewer.OutputHeight));
    }

    /// <summary>A 4K frame read back at 1280x720 is a ninth of the full-size bytes.</summary>
    [Fact]
    public void FourKReadbackShrinksToTheOutputBytes()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), 3840, 2160);
        viewer.SetOutputSize(1280, 720);
        var pixels = new byte[checked((int)(viewer.OutputWidth * viewer.OutputHeight * 4))];
        viewer.Render(new Node(), 0.016);
        viewer.CopyPixels(pixels);

        Assert.Equal(3_686_400, pixels.Length);
        Assert.Equal(33_177_600, 3840 * 2160 * 4);
    }
}
