namespace Turian.Tests;

/// <summary>GPU phase timings and lighting debug views of real headless frames.</summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class GpuPassTimingRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 32;
    const int center = (((size / 2) * size) + (size / 2)) * 4;

    static Node LitPane(Vulkan vulkan)
    {
        var root = new Node();
        SurfaceProgramRenderTests.AddPane(root, PreviewQuadMesh.Get(vulkan), Guid.Empty, 4f, scale: 4f);
        var light = new Node { Position = new Vector3(0, 0, 2), Parent = root };
        light.AddComponent(LightComponent.CreatePointLight(20f, Vector4.One));
        root.Children.Add(light);
        return root;
    }

    /// <summary>A measured frame reports the phases that ran, in submission order, within the render call.</summary>
    [Fact]
    public void MeasuredFrameReportsItsPhasesInOrder()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        var root = LitPane(fixture.Vulkan);

        viewer.Render(root, 0.016);
        Assert.True(viewer.GpuPasses.IsEmpty);
        Assert.Null(viewer.FrameStats.Gpu);

        viewer.CollectStatistics = true;
        viewer.Render(root, 0.016);
        var passes = viewer.GpuPasses.ToArray();
        Assert.SkipWhen(passes.Length == 0, "the device has no timestamps");

        string[] order =
        [
            "Uploads and culling", "Shadow maps", "Probe captures", "Geometry prepass", "Object motion",
            "Ambient occlusion", "Reflections", "Main pass", "Decals", "Temporal antialiasing", "Bloom", "Display pass", "Readback copy",
        ];
        var indices = passes.Select(pass => Array.IndexOf(order, pass.Name)).ToArray();
        Assert.DoesNotContain(-1, indices);
        Assert.Equal(indices.Distinct().Order(), indices);
        Assert.Contains(passes, static pass => pass.Name == "Main pass");
        Assert.Equal("Readback copy", passes[^1].Name);
        Assert.DoesNotContain(passes, static pass => pass.Name == "Decals");
        Assert.All(passes, static pass => Assert.True(double.IsFinite(pass.DurationMilliseconds) &&
            pass.DurationMilliseconds >= 0 && pass.StartMilliseconds >= 0));
        Assert.True(passes.Sum(static pass => pass.DurationMilliseconds) <= viewer.FrameStats.CpuMilliseconds);
        var gpu = Assert.NotNull(viewer.FrameStats.Gpu);
        Assert.True(gpu.MainMilliseconds > 0);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ",
            passes.Select(static pass => $"{pass.Name} {pass.DurationMilliseconds:F3}")));

        // Once warm, timing a frame costs no managed memory beyond what an untimed one does.
        for (var i = 0; i < 4; i++)
        {
            viewer.Render(root, 0.016);
        }

        var timed = AllocationProbe.Minimum(() => viewer.Render(root, 0.016));
        viewer.CollectStatistics = false;
        var untimed = AllocationProbe.Minimum(() => viewer.Render(root, 0.016));
        Assert.True(timed <= untimed, $"timed {timed} B, untimed {untimed} B");
    }

    /// <summary>A sunlit floor reaching into the distance is tinted by more than one shadow cascade.</summary>
    [Fact]
    public void CascadeViewTintsASunlitFloorByDistance()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        const int width = 64;
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), width, width)
        {
            ClearColor = Vector4.Zero,
            DebugView = LightingDebugView.Cascades,
        };
        viewer.Camera.Position = new Vector3(0, 3, 0);
        viewer.Camera.LookIn(new Vector3(0, -3, 15), Vector3.UnitY);
        var root = new Node();
        var floor = new Node
        {
            Parent = root,
            Position = new Vector3(0, 0, 60),
            Scale = new Vector3(120),
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
        };
        floor.AddComponent(new ModelComponent { ModelOverride = PreviewQuadMesh.Get(fixture.Vulkan) });
        root.Children.Add(floor);
        var sun = new Node
        {
            Parent = root,
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 3),
        };
        sun.AddComponent(LightComponent.CreateDirectionalLight(1f, Vector4.One));
        root.Children.Add(sun);

        viewer.Render(root, 0.016);
        var pixels = new byte[width * width * 4];
        viewer.CopyPixels(pixels);

        // BGRA: the tints are red, green, blue and yellow.
        var seen = new int[4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var (blue, green, red) = (pixels[i], pixels[i + 1], pixels[i + 2]);
            if (red > blue + 30 && green > blue + 30 && Math.Abs(red - green) < 20)
            {
                seen[3]++;
            }
            else if (red > green + 30 && red > blue + 30)
            {
                seen[0]++;
            }
            else if (green > red + 30 && green > blue + 30)
            {
                seen[1]++;
            }
            else if (blue > red + 30 && blue > green + 30)
            {
                seen[2]++;
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"tinted pixels {string.Join(",", seen)}");
        Assert.True(seen.Count(static count => count > 50) >= 2, $"tinted pixels {string.Join(",", seen)}");
    }

    /// <summary>Each debug view replaces the lit pane by its term.</summary>
    [Fact]
    public void DebugViewsShowTheirTerm()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        // The views show no bloom, so the lit frame they are compared with has none either.
        using var plain = new VulkanFixture().WithoutSpreadingLight();
        using var viewer = new SceneViewerService(plain.Vulkan, new AssetDatabase(), size, size);
        var root = LitPane(plain.Vulkan);

        var lit = Render(LightingDebugView.None);
        var cascades = Render(LightingDebugView.Cascades);
        var occlusion = Render(LightingDebugView.AmbientOcclusion);
        var reflections = Render(LightingDebugView.Reflections);
        var irradiance = Render(LightingDebugView.Irradiance);
        var normals = Render(LightingDebugView.Normals);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(" | ",
            new[] { lit, cascades, occlusion, reflections, irradiance, normals }
                .Select(static pixel => string.Join(",", pixel))));

        // No directional light, so no cascade tints the pane.
        Assert.Equal(lit, cascades);
        // Unoccluded is white before tone mapping.
        Assert.True(occlusion[0] > 200 && occlusion[1] > 200 && occlusion[2] > 200);
        // Nothing to reflect.
        Assert.Equal([0, 0, 0], reflections[..3]);
        // Only the neutral environment, far darker than the direct light.
        Assert.True(irradiance[1] < lit[1]);
        // The pane faces +Z or -Z: x and y are a half, z is an extreme. BGRA order.
        Assert.InRange(Math.Abs(normals[1] - normals[2]), 0, 2);
        Assert.True(Math.Abs(normals[0] - normals[1]) > 30);
        Assert.Equal(lit, Render(LightingDebugView.None));

        byte[] Render(LightingDebugView view)
        {
            viewer.DebugView = view;
            viewer.Render(root, 0.016);
            var pixels = new byte[size * size * 4];
            viewer.CopyPixels(pixels);
            return pixels.AsSpan(center, 4).ToArray();
        }
    }
}
