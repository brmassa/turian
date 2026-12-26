namespace Turian.Tests;

/// <summary>
/// Ambient occlusion and screen-space reflections, judged by the pixels they change. Lights and shadows are absent,
/// so the flat neutral environment is all that lights a surface. Skipped without a Vulkan device.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class ScreenSpacePassTests : IDisposable
{
    const int size = 256;

    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("turian-screen-space-");
    readonly AssetDatabase database = new();
    readonly GraphicsSettings graphics = new()
    {
        ShadowQuality = RenderQuality.Off,
        GlobalIllumination = RenderQuality.Off,
        AmbientOcclusion = RenderQuality.Off,
        ScreenSpaceReflections = RenderQuality.Off,
        Exposure = 1f,
    };

    readonly Vulkan? vulkan;
    readonly VulkanModel? cube;
    readonly string skipReason = string.Empty;

    /// <summary>A device of its own, whose settings the tests change between frames.</summary>
    public ScreenSpacePassTests()
    {
        var settings = new AppSettings();
        settings.Loaded.Use(graphics);
        try
        {
            vulkan = new Vulkan(Log.Logger, settings);
            cube = Cube(vulkan);
        }
        catch (Exception e)
        {
            skipReason = $"No Vulkan device: {e.Message}";
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        cube?.Dispose();
        vulkan?.Device.Dispose();
        directory.Delete(recursive: true);
    }

    static VulkanModel Cube(Vulkan vulkan)
    {
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        Vector3[] normals =
            [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        foreach (var normal in normals)
        {
            var side = MathF.Abs(normal.Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY;
            var other = Vector3.Cross(normal, side);
            var first = (uint)vertices.Count;
            foreach (var (u, v) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
            {
                vertices.Add(new Vertex((normal + (side * u) + (other * v)) * 0.5f, Vector3.One)
                {
                    Normal = normal,
                    Tangent = new Vector4(side, 1f),
                    Uv = new Vector2(u, v),
                });
            }

            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        return new VulkanModel(vulkan, new ModelBuilder { Vertices = [.. vertices], Indices = [.. indices] });
    }

    Guid Material(float metallic, float roughness, Vector3? color = null) =>
        SurfaceProgramRenderTests.RegisterMaterial(database, directory, new MaterialAsset
        {
            Id = Guid.NewGuid(),
            MetallicFactor = metallic,
            RoughnessFactor = roughness,
            BaseColorFactor = new Vector4(color ?? new Vector3(0.4f), 1f),
        }).Id;

    Node Box(Node root, Vector3 position, Vector3 scale, Guid material)
    {
        var node = new Node { Position = position, Scale = scale, Parent = root };
        node.AddComponent(new ModelComponent
        {
            ModelOverride = cube,
            Materials = [new AssetReference<MaterialAsset>(material)],
        });
        root.Children.Add(node);
        return node;
    }

    // One even ambient colour from every direction, so the tests do not depend on the default environment.
    static Node Scene()
    {
        var sky = new Vector4(0.4f, 0.5f, 0.7f, 1f);
        var root = new Node();
        root.AddComponent(new EnvironmentComponent
        {
            SkyColor = sky,
            HorizonColor = sky,
            GroundColor = sky,
            ShowBackground = false,
        });
        return root;
    }

    /// <summary>A floor at height 0 with a box standing on it.</summary>
    Node FloorAndBox(float floorRoughness = 0.9f, float floorMetallic = 0f, Vector3? color = null)
    {
        var root = Scene();
        Box(root, new Vector3(0, -0.5f, 0), new Vector3(12, 1, 12), Material(floorMetallic, floorRoughness));
        Box(root, new Vector3(0, 0.5f, 0), Vector3.One, Material(0f, 0.9f, color));
        if (color is not null)
        {
            // Shines along +Z, onto the box's camera side only, so the floor gets no highlight of its own.
            var sun = new Node { Parent = root };
            sun.AddComponent(LightComponent.CreateDirectionalLight(8f, Vector4.One));
            root.Children.Add(sun);
        }
        return root;
    }

    static EditorCamera Camera(Vector3 position, Vector3 target, bool orthographic = false)
    {
        var camera = new EditorCamera { IsOrthographic = orthographic, Frustum = 6f, Position = position };
        camera.LookIn(target - position, Vector3.UnitY);
        camera.Resize(size, size);
        return camera;
    }

    // An orthographic camera stands back, so that its near plane does not cut into the floor.
    static EditorCamera Front(bool orthographic = false) => Camera(
        new Vector3(0, 2.5f, -4.5f) * (orthographic ? 4f : 1f), new Vector3(0, orthographic ? 0f : 0.3f, 0),
        orthographic);

    SceneViewerService Viewer()
    {
        var viewer = new SceneViewerService(vulkan!, database, size, size);
        viewer.ClearColor = new Vector4(0.1f, 0.2f, 0.4f, 1f);
        return viewer;
    }

    static byte[] Render(SceneViewerService viewer, Node root, EditorCamera camera, int frames = 3)
    {
        for (var i = 0; i < frames; i++)
        {
            viewer.Render(root, 0.016, camera);
        }

        var pixels = new byte[(int)viewer.Width * (int)viewer.Height * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    byte[] Fresh(Node root, EditorCamera camera, int frames = 3)
    {
        using var viewer = Viewer();
        return Render(viewer, root, camera, frames);
    }

    /// <summary>The BGRA offset of the pixel a world point shows at.</summary>
    static int At(EditorCamera camera, Vector3 world, int width = size)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), camera.GetViewMatrix() * camera.GetProjectionMatrix());
        var x = (int)(((clip.X / clip.W * 0.5f) + 0.5f) * width);
        var y = (int)(((clip.Y / clip.W * 0.5f) + 0.5f) * width);
        return ((y * width) + x) * 4;
    }

    static int Sum(byte[] frame, int at) => frame[at] + frame[at + 1] + frame[at + 2];

    static int Differing(byte[] a, byte[] b, int tolerance) =>
        Enumerable.Range(0, a.Length).Count(i => Math.Abs(a[i] - b[i]) > tolerance);

    /// <summary>Ambient occlusion darkens the contact, leaves open ground alone and goes away when turned off.</summary>
    [Theory]
    [InlineData(RenderQuality.Low, false)]
    [InlineData(RenderQuality.Medium, false)]
    [InlineData(RenderQuality.High, false)]
    [InlineData(RenderQuality.Medium, true)]
    public void OcclusionDarkensContactsOnly(RenderQuality quality, bool orthographic)
    {
        Assert.SkipUnless(vulkan is not null, skipReason);
        var root = FloorAndBox();
        var camera = Front(orthographic);
        using var viewer = Viewer();
        var off = Render(viewer, root, camera);
        graphics.AmbientOcclusion = quality;
        var on = Render(viewer, root, camera);
        graphics.AmbientOcclusion = RenderQuality.Off;

        var contact = At(camera, new Vector3(0, 0, -0.56f));
        Assert.True(Sum(on, contact) < Sum(off, contact) * 0.92, $"contact {Sum(off, contact)} -> {Sum(on, contact)}");
        foreach (var open in new[] { new Vector3(2f, 0, -0.5f), new Vector3(-2f, 0, 0.5f), new Vector3(0, 0, -2f) })
        {
            var at = At(camera, open);
            Assert.InRange(Sum(on, at), Sum(off, at) * 0.98, Sum(off, at) * 1.02);
        }

        Assert.Equal(off, Render(viewer, root, camera));
    }

    /// <summary>
    /// A convex box against nothing occludes nothing, which holds only if the normals of all six faces decode and
    /// silhouette pixels take no occlusion from the background.
    /// </summary>
    [Theory]
    [InlineData(1f, RenderQuality.Medium)]
    [InlineData(-1f, RenderQuality.Medium)]
    [InlineData(1f, RenderQuality.High)]
    [InlineData(-1f, RenderQuality.High)]
    public void ConvexBoxTakesNoOcclusion(float side, RenderQuality quality)
    {
        Assert.SkipUnless(vulkan is not null, skipReason);
        var root = Scene();
        Box(root, Vector3.Zero, new Vector3(2), Material(0f, 0.9f));
        var camera = Camera(new Vector3(3, 2.5f, -3.5f) * side, Vector3.Zero);
        var off = Fresh(root, camera);
        graphics.AmbientOcclusion = quality;
        var on = Fresh(root, camera);

        // Edge pixels of the multisampled silhouette may differ; faces may not.
        Assert.InRange(Differing(off, on, 3), 0, 60);
    }

    /// <summary>A box far in front of a wall leaves no dark outline on it.</summary>
    [Fact]
    public void DistantSurfaceBehindASilhouetteStaysBright()
    {
        Assert.SkipUnless(vulkan is not null, skipReason);
        var root = Scene();
        Box(root, new Vector3(0, 0, 5), new Vector3(20, 20, 1), Material(0f, 0.9f));
        Box(root, Vector3.Zero, Vector3.One, Material(0f, 0.9f));
        var camera = Camera(new Vector3(0, 0, -4), Vector3.Zero);
        var off = Fresh(root, camera);
        graphics.AmbientOcclusion = RenderQuality.Medium;
        var on = Fresh(root, camera);

        Assert.InRange(Differing(off, on, 3), 0, 60);
    }

    static readonly Vector3 Red = new(0.9f, 0.02f, 0.02f);

    // Where the floor mirrors the middle of the box's camera side.
    static readonly Vector3 Mirrored = new(0, -0.5f, -0.5f);

    /// <summary>A smooth floor reflects the box where its mirror image is; a rough one, or none, does not.</summary>
    [Theory]
    [InlineData(RenderQuality.Low, false)]
    [InlineData(RenderQuality.Medium, false)]
    [InlineData(RenderQuality.High, false)]
    [InlineData(RenderQuality.Medium, true)]
    public void SmoothFloorReflectsTheBox(RenderQuality quality, bool orthographic)
    {
        Assert.SkipUnless(vulkan is not null, skipReason);
        var camera = Front(orthographic);
        var smooth = FloorAndBox(0.05f, 1f, Red);
        var rough = FloorAndBox(0.9f, 1f, Red);
        var off = Fresh(smooth, camera);
        var roughOff = Fresh(rough, camera);
        graphics.ScreenSpaceReflections = quality;
        var on = Fresh(smooth, camera, 20);
        var roughOn = Fresh(rough, camera, 20);

        var at = At(camera, Mirrored);
        Assert.True(on[at + 2] > off[at + 2] + 60, $"reflection {off[at + 2]} -> {on[at + 2]}");
        Assert.True(on[at + 2] > on[at] * 2, $"BGR {on[at]},{on[at + 1]},{on[at + 2]}");
        Assert.InRange(Differing(roughOff, roughOn, 2), 0, 60);
        // A ray that meets nothing falls back to the environment.
        var miss = At(camera, new Vector3(2.5f, 0, -0.5f));
        Assert.InRange(Sum(on, miss), Sum(off, miss) - 4, Sum(off, miss) + 4);
    }

    /// <summary>A static view settles: consecutive frames barely differ.</summary>
    [Fact]
    public void StaticViewConverges()
    {
        Assert.SkipUnless(vulkan is not null, skipReason);
        graphics.ScreenSpaceReflections = RenderQuality.Medium;
        graphics.AmbientOcclusion = RenderQuality.Medium;
        var root = FloorAndBox(0.3f, 1f, Red);
        var camera = Front();
        using var viewer = Viewer();
        var earlier = Render(viewer, root, camera, 30);
        var later = Render(viewer, root, camera, 1);

        Assert.InRange(Differing(earlier, later, 6), 0, 100);
    }

    /// <summary>A removed object, a camera cut and a resize leave no trace of the old reflection.</summary>
    [Fact]
    public void HistoryLeavesNoGhost()
    {
        Assert.SkipUnless(vulkan is not null, skipReason);
        graphics.ScreenSpaceReflections = RenderQuality.Medium;
        var root = FloorAndBox(0.05f, 1f, Red);
        var camera = Front();
        using var viewer = Viewer();
        _ = Render(viewer, root, camera, 20);

        var cut = Camera(new Vector3(3.5f, 2.5f, -3f), new Vector3(0, 0.3f, 0));
        var after = Render(viewer, root, cut, 6);
        Assert.InRange(Differing(after, Fresh(root, cut, 6), 12), 0, 600);

        root.Children.RemoveAt(1);
        var empty = Render(viewer, root, cut, 4);
        Assert.InRange(Differing(empty, Fresh(root, cut), 6), 0, 60);

        viewer.Resize(size / 2, size / 2);
        using var small = Viewer();
        small.Resize(size / 2, size / 2);
        Assert.InRange(Differing(Render(viewer, root, cut, 4), Render(small, root, cut, 4), 6), 0, 60);
    }
}
