namespace Turian.Tests;

/// <summary>
/// The geometry prepass only saves shading: every kind of geometry comes out the same with and without it. Skipped
/// without a Vulkan device.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class ScreenSpacePrepassTests : IDisposable
{
    const int size = 192;

    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("turian-prepass-");

    /// <inheritdoc />
    public void Dispose()
    {
        SceneRenderer.ForcePrepass = null;
        directory.Delete(recursive: true);
    }

    sealed class OneModel(Model model) : IRenderDevice
    {
        public Model? GetModel(Guid modelAssetId, AssetDatabase assets) => model;
    }

    static Vulkan? Device(int samples, RenderQuality effects = RenderQuality.Off)
    {
        var settings = new AppSettings();
        settings.Loaded.Use(new GraphicsSettings
        {
            MsaaSamples = samples,
            AmbientOcclusion = effects,
            ScreenSpaceReflections = effects,
        });
        try
        {
            return new Vulkan(Log.Logger, settings);
        }
        catch (Exception)
        {
            return null;
        }
    }

    Guid Material(AssetDatabase database, AlphaMode mode = AlphaMode.Opaque, float alpha = 1f,
        SurfaceProgram? program = null) =>
        SurfaceProgramRenderTests.RegisterMaterial(database, directory, new MaterialAsset
        {
            Id = Guid.NewGuid(),
            AlphaMode = mode,
            AlphaCutoff = 0.5f,
            MetallicFactor = 0f,
            RoughnessFactor = 0.7f,
            BaseColorFactor = new Vector4(0.6f, 0.4f, 0.3f, alpha),
            SurfaceProgram = program,
        }).Id;

    static Node Pane(Node root, Model quad, Guid material, Vector3 position, float scale, Vector3 tilt)
    {
        var node = new Node
        {
            Position = position,
            Scale = new Vector3(scale),
            Parent = root,
            Orientation = Quaternion.CreateFromYawPitchRoll(tilt.Y, tilt.X, tilt.Z),
        };
        var component = new ModelComponent { ModelOverride = quad };
        if (material != Guid.Empty)
        {
            component.Materials = [new AssetReference<MaterialAsset>(material)];
        }

        node.AddComponent(component);
        root.Children.Add(node);
        return node;
    }

    // Intersecting tilted panes of every kind, in front of a back wall, under a shadowing sun.
    Node Scene(Model quad, AssetDatabase database)
    {
        var root = new Node();
        var fragment = FileUtil.GetShaderBytes("standardShader.frag.spv", nameof(StandardRenderSystem));
        var depth = FileUtil.GetShaderBytes("prepass.frag.spv", nameof(StandardRenderSystem));
        var wind = new SurfaceProgram(
            SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindFragment),
            SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindVertex));
        Guid[] materials =
        [
            Guid.Empty,
            Material(database, AlphaMode.Mask),
            Material(database, AlphaMode.Mask, 0.3f),
            Material(database, AlphaMode.Blend, 0.5f),
            Material(database, program: wind),
            Material(database, program: new SurfaceProgram(fragment)),
            Material(database, program: new SurfaceProgram(fragment, Depth: depth)),
            Material(database, AlphaMode.Mask, 0.3f, new SurfaceProgram(fragment)),
        ];
        Pane(root, quad, Guid.Empty, new Vector3(0, 0, 7), 12f, Vector3.Zero);
        for (var i = 0; i < materials.Length; i++)
        {
            var position = new Vector3(((i % 4) - 1.5f) * 1.1f, ((i / 4) - 0.5f) * 1.6f, 4f + (0.1f * i));
            Pane(root, quad, materials[i], position, 1.5f, new Vector3(0.3f * i, 0.5f - (0.17f * i), 0.4f * i));
            // A second, crossing pane: its intersection line shows any disagreement between the two depths.
            Pane(root, quad, Guid.Empty, position, 1f, new Vector3(-0.9f, 0.2f * i, 0.1f));
        }

        var instanced = new Node { Position = new Vector3(0, 0, 3.6f), Parent = root };
        root.Children.Add(instanced);
        instanced.AddComponent(new InstancedModelComponent
        {
            Model = new AssetReference<ModelAsset>(Guid.NewGuid()),
            Instances =
            [
                .. Enumerable.Range(0, 5).Select(static i => new MeshInstance(
                    new Transform { Position = new Vector3(i - 2f, 0, 0.05f * i), Scale = new Vector3(0.4f) })),
            ],
        });
        var decal = new Node { Position = new Vector3(0, 0, 7), Scale = new Vector3(3f), Parent = root };
        decal.AddComponent(new DecalComponent
        {
            Material = new AssetReference<MaterialAsset>(SurfaceProgramRenderTests.RegisterMaterial(database,
                directory, new MaterialAsset
                {
                    Id = Guid.NewGuid(),
                    DecalProgram = new DecalProgram(
                        SurfaceDecalProgramData.Decode(SurfaceDecalProgramData.Vertex),
                        SurfaceDecalProgramData.Decode(SurfaceDecalProgramData.Fragment)),
                }).Id),
        });
        root.Children.Add(decal);
        var sun = new Node { Parent = root, Orientation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.5f, 0f) };
        sun.AddComponent(LightComponent.CreateDirectionalLight(3f, Vector4.One));
        root.Children.Add(sun);
        var services = new ServiceCollection().AddSingleton(database).AddSingleton<IRenderDevice>(new OneModel(quad))
            .BuildServiceProvider();
        root.Awake(null, services);
        return root;
    }

    static byte[] Render(Vulkan vulkan, Node root, AssetDatabase database, bool prepass)
    {
        SceneRenderer.ForcePrepass = prepass;
        using var viewer = new SceneViewerService(vulkan, database, size, size);
        viewer.Render(root, 0.7);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    /// <summary>Opaque, masked, blended, instanced, decal and surface-program geometry match within one step.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void PrepassDoesNotChangeTheImage(int samples)
    {
        var vulkan = Device(samples);
        Assert.SkipUnless(vulkan is not null, "No Vulkan device");
        try
        {
            var database = new AssetDatabase();
            using var quad = (VulkanModel)Quad(vulkan);
            var root = Scene(quad, database);

            var direct = Render(vulkan, root, database, prepass: false);
            var prepassed = Render(vulkan, root, database, prepass: true);

            Assert.True(direct.Distinct().Count() > 20, "the frame is flat");
            var differing = Enumerable.Range(0, direct.Length).Count(i => Math.Abs(direct[i] - prepassed[i]) > 1);
            // Where two panes cross, a sample can hit the very same depth on both, and then the later draw wins.
            Assert.InRange(differing, 0, 4);
        }
        finally
        {
            vulkan.Device.Dispose();
        }
    }

    /// <summary>The effects also run without multisampling, where the prepass copies instead of resolving.</summary>
    [Fact]
    public void EffectsReadThePrepassWithoutMultisampling()
    {
        var vulkan = Device(1, RenderQuality.Medium);
        Assert.SkipUnless(vulkan is not null, "No Vulkan device");
        try
        {
            var database = new AssetDatabase();
            using var quad = (VulkanModel)Quad(vulkan);
            var root = new Node();
            // A floor meeting a wall: the corner is occluded, the open wall is not.
            Pane(root, quad, Guid.Empty, new Vector3(0, 0, 5), 10f, Vector3.Zero);
            Pane(root, quad, Guid.Empty, new Vector3(0, -1, 4), 4f, new Vector3(MathF.PI / 2, 0, 0));
            SceneRenderer.ForcePrepass = null;
            using var viewer = new SceneViewerService(vulkan, database, size, size);
            viewer.DebugView = LightingDebugView.AmbientOcclusion;
            viewer.Render(root, 0.016);
            viewer.Render(root, 0.016);
            var pixels = new byte[size * size * 4];
            viewer.CopyPixels(pixels);

            var values = Enumerable.Range(0, size * size).Select(i => (int)pixels[(i * 4) + 1]).ToArray();
            Assert.True(values.Max() - values.Where(v => v > 50).Min() > 20, "no occlusion in the corner");
        }
        finally
        {
            vulkan.Device.Dispose();
        }
    }

    static Model Quad(Vulkan vulkan)
    {
        var normal = -Vector3.UnitZ;
        Vertex Corner(float x, float y) => new(new Vector3(x, y, 0), Vector3.One)
        {
            Normal = normal,
            Uv = new Vector2(x + 0.5f, 0.5f - y),
            Tangent = new Vector4(1, 0, 0, 1),
        };
        return new VulkanModel(vulkan, new ModelBuilder
        {
            Vertices = [Corner(-0.5f, -0.5f), Corner(0.5f, -0.5f), Corner(0.5f, 0.5f), Corner(-0.5f, 0.5f)],
            Indices = [0, 1, 2, 0, 2, 3],
        });
    }
}
