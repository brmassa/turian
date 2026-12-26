using Stage = Turian.Tests.ShadowPassTests.Stage;

namespace Turian.Tests;

/// <summary>
/// Shadow maps are redrawn only when they would differ: each change is checked in pixels against a viewer that has
/// nothing cached, and an unchanged scene draws no layer. Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">Tells whether this machine has a Vulkan device.</param>
[Collection(SerialTests.Name)]
public sealed class ShadowCacheTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int Size = 256;
    static readonly Vector3 Slanted = Vector3.Normalize(new Vector3(1f, -1f, 0f));

    Stage Scene(out ModelComponent box)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var stage = new Stage(new Vector3(0f, 9f, -7f), Vector3.Zero);
        // Both build on earlier frames, which a fresh viewer does not have.
        stage.Settings.ScreenSpaceReflections = RenderQuality.Off;
        stage.Settings.GlobalIllumination = RenderQuality.Off;
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        box = stage.Box(new Vector3(-0.5f, 1f, -0.5f), new Vector3(0.5f, 2f, 0.5f));
        return stage;
    }

    static byte[] Fresh(Stage stage, double time = 0.016)
    {
        using var viewer = new SceneViewerService(stage.Vulkan, stage.Assets, Size, Size) { ClearColor = Vector4.Zero };
        viewer.Camera.Position = stage.Viewer.Camera.Position;
        viewer.Camera.LookIn(stage.Viewer.Camera.Front, stage.Viewer.Camera.Up);
        viewer.Render(stage.Root, time);
        var pixels = new byte[Size * Size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    // The cached frame must equal one drawn from nothing, after drawing at least one layer.
    static byte[] Redrawn(Stage stage, string change)
    {
        var pixels = stage.Render();
        Assert.True(stage.Viewer.ShadowLayersDrawn > 0, $"nothing redrawn after: {change}");
        Assert.True(pixels.AsSpan().SequenceEqual(Fresh(stage)), $"stale shadows after: {change}");
        return pixels;
    }

    /// <summary>Once drawn, the maps of an unchanged scene and camera are left alone.</summary>
    [Fact]
    public void SteadySceneDrawsNoLayer()
    {
        using var stage = Scene(out _);
        _ = stage.Sun(Slanted);
        _ = stage.Lamp(new Vector3(-2f, 4f, 0f), 10f);

        _ = stage.Render();
        // Without global illumination there is no fifth cascade for the probes.
        Assert.Equal(4 + 6, stage.Viewer.ShadowLayersDrawn);
        var first = stage.Render();
        Assert.Equal(0, stage.Viewer.ShadowLayersDrawn);
        Assert.True(first.AsSpan().SequenceEqual(Fresh(stage)));
    }

    /// <summary>Moving, removing, hiding and unflagging a caster, and moving a light, each redraw what they touch.</summary>
    [Fact]
    public void ChangesReachTheCachedMaps()
    {
        using var stage = Scene(out var box);
        var sun = stage.Sun(Slanted);
        var lamp = stage.Lamp(new Vector3(-3f, 4f, 0f), 10f);
        var node = box.Node!;
        _ = stage.Render();
        var shadow = new Vector3(2f, 0f, 0f);
        var dark = stage.At(stage.Render(), shadow);

        var before = stage.Render();
        for (var step = 1; step <= 4; step++)
        {
            node.Position = new Vector3(0f, 0f, step);
            var moved = Redrawn(stage, "move");
            var point = shadow with { Z = step };
            Assert.True(stage.At(moved, point) < stage.At(before, point) - 20, $"no shadow at step {step}");
            before = moved;
        }

        node.Position = Vector3.Zero;
        _ = Redrawn(stage, "move back");
        box.CastShadows = false;
        Assert.True(stage.At(Redrawn(stage, "cast off"), shadow) > dark + 20);
        box.CastShadows = true;
        Assert.InRange(stage.At(Redrawn(stage, "cast on"), shadow), 0, dark + 2);
        node.IsActive = false;
        Assert.True(stage.At(Redrawn(stage, "deactivated"), shadow) > dark + 20);
        node.IsActive = true;
        Assert.InRange(stage.At(Redrawn(stage, "activated"), shadow), 0, dark + 2);
        _ = node.RemoveComponent(box);
        Assert.True(stage.At(Redrawn(stage, "removed"), shadow) > dark + 20);
        node.AddComponent(box);
        _ = Redrawn(stage, "added");
        lamp.Node!.Position = new Vector3(-3f, 3f, 2f);
        _ = Redrawn(stage, "lamp moved");
        sun.Node!.Orientation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.1f, 0f) * sun.Node.Orientation;
        _ = Redrawn(stage, "sun turned");
        lamp.Intensity = 20f;
        _ = Redrawn(stage, "lamp range");
    }

    /// <summary>A caster whose vertex stage follows the time is redrawn every frame.</summary>
    [Fact]
    public void TimeAnimatedCasterIsRedrawn()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-shadow-wind-");
        try
        {
            using var stage = Scene(out var box);
            var material = SurfaceProgramRenderTests.RegisterMaterial(stage.Assets, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                SurfaceProgram = new SurfaceProgram(
                    SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindFragment),
                    SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindVertex)),
            });
            box.Materials = [new AssetReference<MaterialAsset>(material.Id)];
            _ = stage.Sun(Slanted);

            stage.Viewer.Render(stage.Root, 1.0);
            var pixels = stage.Render(seconds: 0.5);

            Assert.True(stage.Viewer.ShadowLayersDrawn > 0);
            Assert.Equal(Fresh(stage, 1.5), pixels);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>A skinned caster behind the camera casts its pose, and its maps are redrawn only when it moves.</summary>
    [Fact]
    public void PosedCasterOutOfViewIsRedrawn()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(0f, 3f, 1f), new Vector3(0f, 0f, 4f));
        stage.Settings.ScreenSpaceReflections = RenderQuality.Off;
        stage.Settings.GlobalIllumination = RenderQuality.Off;
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        _ = stage.Sun(Vector3.Normalize(new Vector3(0f, -1f, 1f)));
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(stage.Vulkan, SkinnedModelRig.Strip());
        var component = rig.AddStrip(stage.Root, strip, new Vector3(0f, 4f, 0f), 4f);
        var (still, turned) = (new Vector3(-1f, 0f, 4f), new Vector3(1.2f, 0f, 4f));

        var rest = stage.Render();
        SkinnedModelRig.Joint(component, 1).Rotation = new Vector3(0f, 0f, 90f);
        var posed = Redrawn(stage, "pose");

        Assert.Equal(1, stage.Viewer.CullingStats.Culled);
        Assert.InRange(stage.At(posed, still), 0, stage.At(rest, still) + 2);
        Assert.True(stage.At(posed, turned) > stage.At(rest, turned) + 20, "the shadow kept the old pose");
        _ = stage.Render();
        Assert.Equal(0, stage.Viewer.ShadowLayersDrawn);
    }

    /// <summary>A change to a caster too small to show in any map redraws nothing; up close it does.</summary>
    [Fact]
    public void SmallCasterOnlyCountsUpClose()
    {
        using var stage = Scene(out _);
        var speck = stage.Box(new Vector3(-0.004f, -0.004f, -0.004f), new Vector3(0.004f, 0.004f, 0.004f)).Node!;
        speck.Position = new Vector3(3f, 0.5f, 0f);
        var lamp = stage.Lamp(new Vector3(-2f, 4f, 0f), 30f);
        _ = stage.Render();

        speck.Position = new Vector3(3f, 0.6f, 0f);
        _ = stage.Render();
        Assert.Equal(0, stage.Viewer.ShadowLayersDrawn);

        lamp.Node!.Position = new Vector3(3f, 1f, 0f);
        _ = stage.Render();
        speck.Position = new Vector3(3f, 0.5f, 0f);
        _ = stage.Render();
        Assert.True(stage.Viewer.ShadowLayersDrawn > 0);
    }

    /// <summary>The size cut goes by distance in a perspective view and by texel in an orthographic one.</summary>
    [Fact]
    public void ViewsSkipBoxesUnderTheirPixelSize()
    {
        var area = new Rect2D(default, new Extent2D(1000, 1000));
        var perspective = new SceneView(CubeFaces.View(Vector3.Zero, 4), CubeFaces.Projection(0.1f, 100f),
            Vector3.Zero, Vector3.UnitZ, area, minPixels: 2f);
        var ortho = new SceneView(Matrix4x4.CreateLookAt(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(10f, 10f, 0f, 100f), Vector3.Zero, Vector3.UnitZ, area, minPixels: 2f);
        static Bounds At(float z, float half) =>
            new(new Vector3(-half, -half, z - half), new Vector3(half, half, z + half));

        // Radius 1.7 cm covers about 4 pixels at 2 m and under one at 20 m.
        Assert.True(perspective.Sees(At(2f, 0.01f)));
        Assert.False(perspective.Sees(At(20f, 0.01f)));
        // A pixel of the orthographic view is 1 cm wherever the box is.
        Assert.False(ortho.Sees(At(2f, 0.01f)));
        Assert.True(ortho.Sees(At(20f, 0.02f)));
    }

    /// <summary>Shadows add no managed allocation to a steady frame, with a still or a moving camera.</summary>
    [Fact]
    public void ShadowFramesDoNotAllocate()
    {
        using var stage = Scene(out _);
        // Keeps the depth prepass in both runs, so only the shadows differ.
        stage.Settings.GlobalIllumination = RenderQuality.Medium;
        _ = stage.Sun(Slanted);
        _ = stage.Lamp(new Vector3(-2f, 4f, 0f), 10f);
        var step = 0;

        long Measure(float travel)
        {
            // Until the runtime has optimised the code, which itself drops some allocations.
            for (var i = 0; i < 1000; i++)
            {
                Frame();
            }

            return AllocationProbe.Minimum(() =>
            {
                for (var i = 0; i < 20; i++)
                {
                    Frame();
                }
            });

            void Frame()
            {
                stage.Viewer.Camera.Position = new Vector3(travel * (step++ % 7), 9f, -7f);
                stage.Viewer.Render(stage.Root, 0.016);
            }
        }

        foreach (var travel in new[] { 0f, 0.3f })
        {
            var with = Measure(travel);
            stage.Settings.ShadowQuality = RenderQuality.Off;
            var without = Measure(travel);
            stage.Settings.ShadowQuality = RenderQuality.High;

            TestContext.Current.TestOutputHelper!.WriteLine($"travel {travel}: {with} with, {without} without");
            Assert.True(with <= without, $"travel {travel}: {with} bytes with shadows, {without} without");
        }
    }
}
