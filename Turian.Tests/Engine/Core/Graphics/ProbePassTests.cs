namespace Turian.Tests;

/// <summary>
/// Pixels of the environment, sky, reflection probes and irradiance volumes. Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class ProbePassTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int middle = ProbeScene.Size / 2;

    ProbeScene Scene()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        return new ProbeScene(fixture.Vulkan);
    }

    static EnvironmentComponent Flat(Vector3 color, bool background = false, float intensity = 1f) => new()
    {
        SkyColor = new Vector4(color, 1f),
        HorizonColor = new Vector4(color, 1f),
        GroundColor = new Vector4(color, 1f),
        ShowBackground = background,
        Intensity = intensity,
    };

    /// <summary>Without lights or an environment component the default gradient lights from above, unseen.</summary>
    [Fact]
    public void DefaultGradientLightsFromAboveAndIsNotDrawn()
    {
        using var scene = Scene();
        scene.AddSphere(Vector3.Zero, 2f, scene.Material(Vector4.One));
        scene.Look(new Vector3(0, 0, 3), Vector3.Zero);

        scene.Render();
        scene.Shot("environment-default");

        var top = scene.At(middle, middle - 30);
        var bottom = scene.At(middle, middle + 30);
        Assert.True(top.B > bottom.B + 20 && bottom.R > 10, $"top {top}, bottom {bottom}");
        Assert.Equal((0, 0, 0, 0), scene.At(4, 4));
    }

    /// <summary>A component's colours tint the surfaces, and its sky is drawn only when asked for.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnvironmentTintsAndDrawsItsSkyWhenAsked(bool background)
    {
        using var scene = Scene();
        scene.Add(Flat(new Vector3(0.6f, 0.02f, 0.02f), background));
        scene.AddSphere(Vector3.Zero, 2f, scene.Material(Vector4.One));
        scene.Viewer.ClearColor = new Vector4(0f, 1f, 0f, 0.5f);
        scene.Look(new Vector3(0, 0, 3), Vector3.Zero);

        scene.Render(2);
        scene.Shot($"sky-{background}");

        var surface = scene.At(middle, middle);
        Assert.True(surface.R > 80 && surface.G < 60 && surface.A == 255, $"surface {surface}");
        var sky = scene.At(4, 4);
        if (background)
        {
            Assert.True(sky.R > 80 && sky.G < 60 && sky.A == 255, $"sky {sky}");
        }
        else
        {
            Assert.Equal((0, 255, 0, 128), sky);
        }
    }

    /// <summary>
    /// A panorama's texels appear in their world directions, in the sky and in a mirror; rotation turns both.
    /// </summary>
    [Fact]
    public void PanoramaKeepsItsOrientationInSkyAndMirror()
    {
        using var scene = Scene();
        var panorama = scene.Panorama(static d => d.X > 0.8f ? new Vector3(1, 0, 0)
            : d.Y > 0.8f ? new Vector3(0, 0, 1)
            : d.Z < -0.8f ? new Vector3(0, 1, 0)
            : new Vector3(0.02f));
        var environment = scene.Add(new EnvironmentComponent { Source = EnvironmentSource.Texture, Texture = panorama });

        scene.Look(Vector3.Zero, Vector3.UnitX);
        scene.Render();
        scene.Shot("sky-panorama-x");
        var east = scene.At(middle, middle);
        scene.Look(Vector3.Zero, -Vector3.UnitZ);
        scene.Render();
        var north = scene.At(middle, middle);
        scene.Look(Vector3.Zero, new Vector3(0.05f, 1f, 0f));
        scene.Render();
        var up = scene.At(middle, middle);
        environment.Rotation = 90f;
        scene.Look(Vector3.Zero, -Vector3.UnitZ);
        scene.Render();
        var turned = scene.At(middle, middle);

        Assert.True(east.R > 150 && east.G < 60, $"+X {east}");
        Assert.True(north.G > 150 && north.R < 60, $"-Z {north}");
        Assert.True(up.B > 150 && up.R < 60, $"+Y {up}");
        Assert.True(turned.R > 150 && turned.G < 60, $"+X turned to -Z {turned}");

        // Looking down -Z at a mirror: its right side reflects +X, its top +Y.
        environment.Rotation = 0f;
        scene.AddSphere(Vector3.Zero, 2f, scene.Material(Vector4.One, metallic: 1f, roughness: 0.04f));
        scene.Look(new Vector3(0, 0, 3), Vector3.Zero);
        scene.Render(2);
        scene.Shot("sky-mirror");
        var right = scene.At(middle + 27, middle);
        var top = scene.At(middle, middle - 27);
        var left = scene.At(middle - 27, middle);
        Assert.True(right.R > 100 && right.B < 80, $"right {right}");
        Assert.True(top.B > 100 && top.R < 80, $"top {top}");
        Assert.True(left.R < 80, $"left {left}");
    }

    /// <summary>A white wall facing a glowing red one turns red with global illumination, and only with it.</summary>
    [Fact]
    public void IrradianceVolumeBouncesColourOntoAWall()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var on = Bounce(RenderQuality.Medium, "gi-bounce-on");
        var off = Bounce(RenderQuality.Off, "gi-bounce-off");

        Assert.True(on.R > 40 && on.R > on.G + 30, $"with GI {on}");
        Assert.True(off.R < 5, $"without GI {off}");
    }

    (int R, int G, int B, int A) Bounce(RenderQuality quality, string shot)
    {
        using var vulkan = new GiDevice(quality);
        using var scene = new ProbeScene(vulkan.Vulkan);
        scene.Add(Flat(Vector3.Zero));
        scene.AddBox(new Vector3(-2.2f, 0, 0), new Vector3(0.4f, 4, 4), scene.Material(Vector4.One));
        scene.AddBox(new Vector3(2.2f, 0, 0), new Vector3(0.4f, 4, 4), scene.Glowing(new Vector3(4, 0, 0)));
        scene.AddBox(new Vector3(0, -2.2f, 0), new Vector3(4.8f, 0.4f, 4), scene.Material(Vector4.One));
        scene.Add(new IrradianceVolumeComponent { Size = new Vector3(5f, 5f, 5f), BlendDistance = 0.1f });
        scene.Look(new Vector3(1.5f, 0.5f, 4f), new Vector3(-2f, -0.5f, 0f));
        scene.Render(80);
        scene.Shot(shot);
        return scene.At(middle - 10, middle);
    }

    /// <summary>Probes inside a sealed room do not take over the bright sky outside.</summary>
    [Fact]
    public void SealedRoomDoesNotLeakTheSky()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var open = Room(sealedRoom: false);
        var closed = Room(sealedRoom: true);

        Assert.True(open.G > 100, $"open room {open}");
        Assert.True(closed.G < 50, $"sealed room {closed}");
    }

    (int R, int G, int B, int A) Room(bool sealedRoom)
    {
        using var scene = new ProbeScene(fixture.Vulkan);
        scene.Add(Flat(Vector3.One));
        var white = scene.Material(new Vector4(0.7f, 0.7f, 0.7f, 1f));
        for (var face = 0; face < 6; face++)
        {
            // The open room lacks its ceiling and the wall behind the camera.
            if (!sealedRoom && face is 2 or 4)
            {
                continue;
            }

            var normal = CubeFaces.Forward(face);
            var size = new Vector3(4f) - Vector3.Abs(normal) * 3.5f;
            scene.AddBox(normal * 1.75f, size, white);
        }

        scene.Add(new IrradianceVolumeComponent { Size = new Vector3(5.6f), BlendDistance = 0.1f });
        scene.Look(new Vector3(0, 0, 1.2f), new Vector3(0, -0.3f, -1.5f));
        scene.Render(400);
        scene.Shot(sealedRoom ? "gi-room-sealed" : "gi-room-open");
        return scene.At(middle, middle);
    }

    /// <summary>A mirror inside a reflection probe shows each coloured wall on its side.</summary>
    [Fact]
    public void ReflectionProbeShowsTheRoomOnTheRightSides()
    {
        using var scene = Scene();
        scene.Add(Flat(Vector3.Zero));
        scene.AddBox(new Vector3(3, 0, 0), new Vector3(0.2f, 5, 8), scene.Glowing(Vector3.UnitX));
        scene.AddBox(new Vector3(-3, 0, 0), new Vector3(0.2f, 5, 8), scene.Glowing(Vector3.UnitY));
        scene.AddSphere(Vector3.Zero, 2f, scene.Material(Vector4.One, metallic: 1f, roughness: 0.04f));
        scene.Look(new Vector3(0, 0, 3), Vector3.Zero);
        scene.Render(6);
        var without = scene.At(middle + 27, middle);

        var probe = scene.Add(new ReflectionProbeComponent { Size = new Vector3(8f) }, new Vector3(0, 1.6f, 0));
        scene.Render(8);
        scene.Shot("reflection-probe");
        var right = scene.At(middle + 27, middle);
        var left = scene.At(middle - 27, middle);

        Assert.True(without.R < 10, $"without {without}");
        Assert.True(right.R > 100 && right.G < 40, $"right {right}");
        Assert.True(left.G > 100 && left.R < 40, $"left {left}");

        probe.UpdateMode = ProbeUpdateMode.Realtime;
        probe.Intensity = 0f;
        scene.Render(14);
        Assert.True(scene.At(middle + 27, middle).R < 10);
    }

    /// <summary>Once everything is captured, probe lighting adds no allocation to a frame.</summary>
    [Fact]
    public void SteadyFramesAllocateNoMoreThanAPlainScene() =>
        Assert.True(SteadyBytes(probes: true) <= SteadyBytes(probes: false));

    long SteadyBytes(bool probes)
    {
        using var scene = Scene();
        scene.AddBox(new Vector3(0, -1, 0), new Vector3(4, 0.2f, 4), scene.Material(Vector4.One));
        if (probes)
        {
            scene.Add(new EnvironmentComponent());
            scene.Add(new ReflectionProbeComponent { UpdateMode = ProbeUpdateMode.Realtime });
            scene.Add(new IrradianceVolumeComponent { Size = new Vector3(4f) });
        }

        scene.Look(new Vector3(0, 1, 3), Vector3.Zero);
        scene.Render(60);
        return AllocationProbe.Minimum(() => scene.Viewer.Render(scene.Root, 0.016));
    }

    /// <summary>A device with its own global illumination setting.</summary>
    sealed class GiDevice : IDisposable
    {
        public Vulkan Vulkan { get; }

        public GiDevice(RenderQuality quality)
        {
            var settings = new AppSettings();
            settings.Loaded.Use(new GraphicsSettings { GlobalIllumination = quality });
            Vulkan = new Vulkan(Log.Logger, settings);
        }

        public void Dispose() => Vulkan.Device.Dispose();
    }
}
