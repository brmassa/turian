namespace Turian.Tests;

/// <summary>
/// Shadows as they reach the screen: each scene is rendered headless and compared pixel by pixel at projected world
/// points. Skipped without a Vulkan device. Set <c>TURIAN_SHADOW_IMAGES</c> to a folder to keep the frames as PNGs.
/// </summary>
/// <param name="fixture">Tells whether this machine has a Vulkan device.</param>
[Collection(SerialTests.Name)]
public sealed class ShadowPassTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int Size = 256;
    static readonly Vector3 Slanted = Vector3.Normalize(new Vector3(1f, -1f, 0f));
    static readonly Vector3 Shadowed = new(2f, 0f, 0f);
    static readonly Vector3 Lit = new(2f, 0f, 2f);

    internal sealed class Stage : IDisposable
    {
        readonly List<VulkanModel> models = [];
        public readonly GraphicsSettings Settings = new() { AmbientOcclusion = RenderQuality.Off };
        public readonly Vulkan Vulkan;
        public readonly SceneViewerService Viewer;
        public readonly Node Root = new();
        public readonly AssetDatabase Assets = new();

        public Stage(Vector3 eye, Vector3 target)
        {
            var app = new AppSettings();
            app.Loaded.Use(Settings);
            Vulkan = new Vulkan(Log.Logger, app);
            Viewer = new SceneViewerService(Vulkan, Assets, Size, Size) { ClearColor = Vector4.Zero };
            Aim(eye, target);

            // No sky light, so a shadow holds only what the lamps under test leave.
            var sky = new Node { Parent = Root };
            sky.AddComponent(new EnvironmentComponent { Intensity = 0f });
            Root.Children.Add(sky);
        }

        public void Aim(Vector3 eye, Vector3 target)
        {
            Viewer.Camera.Position = eye;
            Viewer.Camera.LookIn(target - eye, Vector3.UnitY);
        }

        public ModelComponent Box(Vector3 min, Vector3 max)
        {
            var builder = new ModelBuilder();
            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            for (var face = 0; face < 6; face++)
            {
                var normal = CubeFaces.Forward(face);
                var side = face < 2 ? Vector3.UnitY : Vector3.UnitX;
                var up = Vector3.Cross(normal, side);
                var first = (uint)vertices.Count;
                foreach (var (u, v) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                {
                    var unit = normal + side * u + up * v;
                    var position = (min + max) / 2f + unit * (max - min) / 2f;
                    vertices.Add(new Vertex(position, Vector3.One) { Normal = normal });
                }

                indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
            }

            builder.Vertices = [.. vertices];
            builder.Indices = [.. indices];
            var model = new VulkanModel(Vulkan, builder);
            models.Add(model);
            var component = new ModelComponent { ModelOverride = model };
            var node = new Node { Parent = Root };
            node.AddComponent(component);
            Root.Children.Add(node);
            return component;
        }

        public LightComponent Sun(Vector3 direction, float intensity = 2f)
        {
            var light = LightComponent.CreateDirectionalLight(intensity, Vector4.One);
            var axis = Vector3.Cross(Vector3.UnitZ, direction);
            var angle = MathF.Acos(Vector3.Dot(Vector3.UnitZ, direction));
            var node = new Node
            {
                Parent = Root,
                Orientation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle),
            };
            node.AddComponent(light);
            Root.Children.Add(node);
            return light;
        }

        public LightComponent Lamp(Vector3 position, float intensity)
        {
            var light = LightComponent.CreatePointLight(intensity, Vector4.One);
            var node = new Node { Parent = Root, Position = position };
            node.AddComponent(light);
            Root.Children.Add(node);
            return light;
        }

        public byte[] Render(string? name = null, double seconds = 0.016)
        {
            Viewer.Render(Root, seconds);
            var pixels = new byte[Size * Size * 4];
            Viewer.CopyPixels(pixels);
            if (name is not null && Environment.GetEnvironmentVariable("TURIAN_SHADOW_IMAGES") is { } folder)
            {
                PngEncoder.Save(Path.Combine(folder, $"shadows-{name}.png"), new RasterImage(Size, Size, pixels));
            }

            return pixels;
        }

        // Green of the pixel that shows a world point.
        public int At(byte[] pixels, Vector3 world)
        {
            var camera = Viewer.Camera;
            var clip = Vector4.Transform(new Vector4(world, 1f),
                camera.GetViewMatrix() * camera.GetProjectionMatrix());
            var x = (int)((clip.X / clip.W * 0.5f + 0.5f) * Size);
            var y = (int)((clip.Y / clip.W * 0.5f + 0.5f) * Size);
            Assert.InRange(x, 0, Size - 1);
            Assert.InRange(y, 0, Size - 1);
            return pixels[(y * Size + x) * 4 + 1];
        }

        public void Dispose()
        {
            Viewer.Dispose();
            foreach (var model in models)
            {
                model.Dispose();
            }

            Vulkan.Device.Dispose();
        }
    }

    Stage BoxOverGround(out ModelComponent box)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var stage = new Stage(new Vector3(0f, 8f, -6f), Vector3.Zero);
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        box = stage.Box(new Vector3(-0.5f, 1f, -0.5f), new Vector3(0.5f, 2f, 0.5f));
        return stage;
    }

    /// <summary>A box shadows the ground where the sun's rays put it, at every quality that casts.</summary>
    [Theory]
    [InlineData(RenderQuality.Low)]
    [InlineData(RenderQuality.Medium)]
    [InlineData(RenderQuality.High)]
    public void SunCastsTheBoxOntoTheGround(RenderQuality quality)
    {
        using var stage = BoxOverGround(out _);
        stage.Settings.ShadowQuality = quality;
        _ = stage.Sun(Slanted);

        var pixels = stage.Render($"sun-{quality}");

        var lit = stage.At(pixels, Lit);
        Assert.InRange(stage.At(pixels, Shadowed), 0, lit / 2);
        Assert.InRange(stage.At(pixels, new Vector3(-2f, 0f, 0f)), lit - 6, lit + 6);
        // Just inside and just outside the far edge of the shadow, at x = 2.5.
        Assert.InRange(stage.At(pixels, new Vector3(2.3f, 0f, 0f)), 0, lit / 2);
        Assert.InRange(stage.At(pixels, new Vector3(2.8f, 0f, 0f)), lit - 6, lit + 6);
    }

    /// <summary>The light, the caster and the quality setting each remove the shadow, and restore it.</summary>
    [Fact]
    public void ShadowTogglesRemoveTheShadow()
    {
        using var stage = BoxOverGround(out var box);
        var sun = stage.Sun(Slanted);
        bool Dark(byte[] pixels) => stage.At(pixels, Shadowed) < stage.At(pixels, Lit) / 2;
        Assert.True(Dark(stage.Render()));

        sun.CastShadows = false;
        Assert.False(Dark(stage.Render()), "light");
        sun.CastShadows = true;
        box.CastShadows = false;
        Assert.False(Dark(stage.Render()), "model");
        box.CastShadows = true;
        stage.Settings.ShadowQuality = RenderQuality.Off;
        Assert.False(Dark(stage.Render()), "quality");
        stage.Settings.ShadowQuality = RenderQuality.Low;
        Assert.True(Dark(stage.Render()), "quality restored");
        stage.Settings.GlobalIllumination = RenderQuality.Off;
        Assert.True(Dark(stage.Render()), "without the capture cascade");
    }

    /// <summary>A shadow stays on the same spot of the ground while the camera moves and turns.</summary>
    [Fact]
    public void ShadowStaysPutWhenTheCameraMoves()
    {
        using var stage = BoxOverGround(out _);
        _ = stage.Sun(Slanted);

        for (var step = 0; step < 5; step++)
        {
            stage.Aim(new Vector3(step * 0.31f, 8f - step * 0.17f, -6f - step * 0.23f), new Vector3(step * 0.2f, 0, 0));
            var pixels = stage.Render();

            var lit = stage.At(pixels, Lit);
            Assert.InRange(stage.At(pixels, new Vector3(2.3f, 0f, 0f)), 0, lit / 2);
            Assert.InRange(stage.At(pixels, new Vector3(0.9f, 0f, 0f)), 0, lit / 2);
            Assert.InRange(stage.At(pixels, new Vector3(2.8f, 0f, 0f)), lit - 6, lit + 6);
        }
    }

    /// <summary>A caster far above the near plane of every cascade still shadows the ground.</summary>
    [Fact]
    public void CasterHighTowardsTheSunStillCasts()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(0f, 8f, -6f), Vector3.Zero);
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        _ = stage.Box(new Vector3(-1f, 150f, -1f), new Vector3(1f, 151f, 1f));
        _ = stage.Sun(Vector3.Normalize(new Vector3(0.001f, -1f, 0f)));

        var pixels = stage.Render("high-caster");

        Assert.InRange(stage.At(pixels, new Vector3(-0.15f, 0f, 0f)), 0, stage.At(pixels, new Vector3(3f, 0f, 0f)) / 2);
    }

    /// <summary>With one cascade or four, boxes near the camera and far down the shadow distance are shadowed.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void EveryCascadeCountShadowsNearAndFar(int count)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(0f, 30f, -30f), new Vector3(0f, 0f, 15f));
        _ = stage.Box(new Vector3(-60f, -1f, -60f), new Vector3(60f, 0f, 90f));
        _ = stage.Box(new Vector3(-3f, 2f, -3f), new Vector3(3f, 3f, 3f));
        _ = stage.Box(new Vector3(-3f, 2f, 37f), new Vector3(3f, 3f, 43f));
        stage.Sun(Slanted).ShadowCascades = count;

        var pixels = stage.Render($"cascades-{count}");

        foreach (var z in new[] { 0f, 40f })
        {
            var lit = stage.At(pixels, new Vector3(5f, 0f, z + 10f));
            Assert.InRange(stage.At(pixels, new Vector3(4.5f, 0f, z)), 0, lit / 2);
            Assert.InRange(stage.At(pixels, new Vector3(9f, 0f, z)), lit - 6, lit + 6);
        }
    }

    /// <summary>A light's own resolution sharpens or softens its shadow edges, for a sun and for a lamp.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResolutionChangesEdgeSharpness(bool sun)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(0f, 8f, -6f), Vector3.Zero);
        stage.Settings.ShadowQuality = RenderQuality.Medium;
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        _ = stage.Box(new Vector3(-0.5f, 1f, -0.5f), new Vector3(0.5f, 1.2f, 0.5f));
        var light = sun ? stage.Sun(Slanted) : stage.Lamp(new Vector3(-2f, 4f, 0f), 30f);
        light.SourceSize = 0f;
        light.ShadowCascades = 1;

        // Pixels neither lit nor shadowed along a line across the shadow's side edge.
        int Penumbra(ShadowResolution resolution, Vector3 shadowed, Vector3 lit)
        {
            light.ShadowResolution = resolution;
            var pixels = stage.Render($"{(sun ? "sun" : "lamp")}-{resolution}");
            int dark = stage.At(pixels, shadowed), bright = stage.At(pixels, lit);
            Assert.True(bright - dark > 40, $"no shadow at {resolution}: {dark} and {bright}");
            var margin = (bright - dark) / 8;
            var count = 0;
            for (var i = 0; i <= 200; i++)
            {
                var value = stage.At(pixels, Vector3.Lerp(shadowed, lit, i / 200f));
                count += value > dark + margin && value < bright - margin ? 1 : 0;
            }

            return count;
        }

        // Close up on the edge, so a texel spans several pixels.
        var x = sun ? 1.1f : 0.8f;
        stage.Aim(new Vector3(x + 1.5f, 1.2f, 0.6f), new Vector3(x, 0f, 0.6f));
        var inside = new Vector3(x, 0f, 0.2f);
        var outside = new Vector3(x, 0f, 1.1f);
        var low = Penumbra(ShadowResolution.Low, inside, outside);
        var high = Penumbra(ShadowResolution.VeryHigh, inside, outside);

        Assert.True(low > high * 2, $"penumbra samples: {low} at Low, {high} at VeryHigh");
    }

    /// <summary>A light's shadow settings survive saving a scene, and the cascade count stays within 1 to 4.</summary>
    [Fact]
    public void ShadowSettingsSurviveSerialization()
    {
        var node = new Node();
        var light = LightComponent.CreateDirectionalLight(1f, Vector4.One);
        light.ShadowResolution = ShadowResolution.VeryHigh;
        light.ShadowCascades = 2;
        node.AddComponent(light);

        var loaded = Serializer.LoadData<Node>(Serializer.Serialize(node))!.GetComponent<LightComponent>()!;

        Assert.Equal(ShadowResolution.VeryHigh, loaded.ShadowResolution);
        Assert.Equal(2, loaded.ShadowCascades);
        light.ShadowCascades = 9;
        Assert.Equal(4, light.ShadowCascades);
        light.ShadowCascades = 0;
        Assert.Equal(1, light.ShadowCascades);
    }

    /// <summary>A grazing sun lights a large flat ground evenly, without self-shadowing stripes.</summary>
    [Theory]
    [InlineData(RenderQuality.Low)]
    [InlineData(RenderQuality.High)]
    public void GrazingSunLeavesNoAcne(RenderQuality quality)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(0f, 6f, -10f), new Vector3(0f, 0f, 4f));
        stage.Settings.ShadowQuality = quality;
        _ = stage.Box(new Vector3(-60f, -1f, -60f), new Vector3(60f, 0f, 60f));
        _ = stage.Sun(Vector3.Normalize(new Vector3(1f, -0.12f, 0.4f)), 8f);

        var shadowed = stage.Render($"grazing-{quality}");
        stage.Settings.ShadowQuality = RenderQuality.Off;
        var open = stage.Render();

        var darker = 0;
        for (var i = 1; i < open.Length; i += 4)
        {
            darker += open[i] - shadowed[i] > 3 ? 1 : 0;
        }

        Assert.InRange(darker, 0, Size * Size / 1000);
    }

    /// <summary>
    /// A lamp shadows through its downward face onto the ground, and through a side face onto a wall; without
    /// <see cref="LightComponent.CastShadows"/> neither is dark.
    /// </summary>
    [Fact]
    public void LampCastsThroughItsCubeFaces()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(-3f, 7f, -7f), new Vector3(1f, 0.5f, 0f));
        _ = stage.Box(new Vector3(-8f, -1f, -8f), new Vector3(8f, 0f, 8f));
        _ = stage.Box(new Vector3(4f, 0f, -4f), new Vector3(5f, 5f, 4f));
        // One box under the lamp and one between it and the wall.
        _ = stage.Box(new Vector3(-0.4f, 1f, -0.4f), new Vector3(0.4f, 1.3f, 0.4f));
        _ = stage.Box(new Vector3(2f, 2.6f, -0.4f), new Vector3(2.3f, 3.4f, 0.4f));
        var lamp = stage.Lamp(new Vector3(0f, 3f, 0f), 30f);
        var floor = (Shadowed: new Vector3(0.4f, 0f, -0.3f), Lit: new Vector3(0.4f, 0f, -2f));
        var wall = (Shadowed: new Vector3(4f, 3f, 0f), Lit: new Vector3(4f, 3f, -2f));

        var pixels = stage.Render("lamp");
        lamp.CastShadows = false;
        var open = stage.Render();

        foreach (var (shadowed, lit) in new[] { floor, wall })
        {
            Assert.InRange(stage.At(pixels, shadowed), 0, stage.At(open, shadowed) / 2);
            Assert.InRange(stage.At(pixels, lit), stage.At(open, lit) - 6, stage.At(open, lit) + 6);
        }
    }

    /// <summary>Each of several lamps reads the cube that was drawn for it.</summary>
    [Fact]
    public void SeveralLampsEachCastTheirOwnShadow()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var stage = new Stage(new Vector3(0f, 12f, -8f), Vector3.Zero);
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        var centres = new[] { -4f, 0f, 4f };
        foreach (var x in centres)
        {
            _ = stage.Box(new Vector3(x - 0.4f, 1f, -0.4f), new Vector3(x + 0.4f, 1.3f, 0.4f));
        }

        // The first lamp alone takes cube 0, then two more arrive and the array grows.
        _ = stage.Lamp(new Vector3(-4f, 3f, 0f), 6f);
        var one = stage.Render();
        _ = stage.Lamp(new Vector3(0f, 3f, 0f), 6f);
        _ = stage.Lamp(new Vector3(4f, 3f, 0f), 6f);
        var three = stage.Render("lamps");

        Assert.InRange(stage.At(one, new Vector3(-3.6f, 0f, -0.3f)), 0, stage.At(one, new Vector3(-3.6f, 0f, -2f)) / 2);
        foreach (var x in centres)
        {
            var under = new Vector3(x + 0.4f, 0f, -0.3f);
            Assert.InRange(stage.At(three, under), 0, stage.At(three, new Vector3(x + 0.4f, 0f, -2f)) * 3 / 4);
        }
    }
}
