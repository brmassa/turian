namespace Turian.Tests;

/// <summary>
/// How far surfaces move between frames, read from the motion debug view, and what temporal antialiasing makes of it.
/// Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">Tells whether this machine has a Vulkan device.</param>
[Collection(SerialTests.Name)]
public sealed class MotionRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int middle = ProbeScene.Size / 2;

    /// <summary>Glowing boxes in front of a black background, on a device with settings of its own.</summary>
    sealed class Stage : IDisposable
    {
        readonly Vulkan vulkan;
        readonly ServiceProvider services;

        public GraphicsSettings Settings { get; }

        public ProbeScene Scene { get; }

        public Stage(int samples)
        {
            Settings = new GraphicsSettings
            {
                MsaaSamples = samples,
                Bloom = 0f,
                GlobalIllumination = RenderQuality.Off,
                ScreenSpaceReflections = RenderQuality.Off,
                AmbientOcclusion = RenderQuality.Off,
                ShadowQuality = RenderQuality.Off,
            };
            var app = new AppSettings();
            app.Loaded.Use(Settings);
            vulkan = new Vulkan(Log.Logger, app);
            Scene = new ProbeScene(vulkan);
            Scene.Add(new EnvironmentComponent { Intensity = 0f });
            Scene.Look(new Vector3(0f, 0f, 4f), Vector3.Zero);
            services = new ServiceCollection().AddSingleton(Scene.Database)
                .AddSingleton<IRenderDevice>(new FixedDevice(PreviewSphereMesh.Get(vulkan))).BuildServiceProvider();
        }

        /// <summary>Adds a glowing box and returns its node.</summary>
        public Node Box(Vector3 center, Vector3 size)
        {
            Scene.AddBox(center, size, Scene.Glowing(new Vector3(0.4f)));
            return Scene.Root.Children[^1];
        }

        public VulkanModel Upload(ModelBuilder builder) => new(vulkan, builder);

        public void Awake(Node node) => node.Awake(Scene.Root, services);

        public byte[] Frame(int frames = 1) => [.. Scene.Render(frames)];

        /// <summary>Renders a frame and returns how much motion the view shows across and along the height.</summary>
        public (int Across, int Along) Motion(int x, int y)
        {
            Scene.Viewer.DebugView = LightingDebugView.Motion;
            _ = Frame();
            var (r, g, _, _) = Scene.At(x, y);
            return (r, g);
        }

        public void Dispose()
        {
            Scene.Dispose();
            services.Dispose();
            vulkan.Device.Dispose();
        }
    }

    sealed class FixedDevice(Model model) : IRenderDevice
    {
        public Model GetModel(Guid modelAssetId, AssetDatabase assets) => model;
    }

    Stage Open(int samples = 1)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        return new Stage(samples);
    }

    /// <summary>
    /// Only a box that moves has motion, in the direction it moves, and none in the frame it appears in or once it rests.
    /// </summary>
    /// <param name="samples">The samples of multisampling.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void OnlyMovingObjectsHaveMotion(int samples)
    {
        using var stage = Open(samples);
        var still = stage.Box(new Vector3(-0.8f, 0f, 0f), new Vector3(0.6f));
        var moving = stage.Box(new Vector3(0.6f, 0f, 0f), new Vector3(0.6f));
        Assert.Equal((0, 0), stage.Motion(middle + 20, middle));
        Assert.Equal((0, 0), stage.Motion(middle + 20, middle));

        moving.Position += new Vector3(0.1f, 0f, 0f);
        var across = stage.Motion(middle + 20, middle);
        Assert.True(across is { Across: > 40, Along: 0 }, $"moved across: {across}");
        Assert.Equal(0, stage.Scene.At(middle - 27, middle).R);

        moving.Position += new Vector3(0f, 0.2f, 0f);
        var along = stage.Motion(middle + 20, middle);
        Assert.True(along.Across == 0 && along.Along > across.Across, $"moved up: {along}");
        Assert.Equal((0, 0), stage.Motion(middle + 20, middle));

        still.IsActive = false;
        _ = stage.Frame(3);
        still.Position += new Vector3(0f, 0.2f, 0f);
        still.IsActive = true;
        Assert.Equal((0, 0), stage.Motion(middle - 27, middle));
    }

    /// <summary>A moving box behind a still one leaves the pixels of the still one alone.</summary>
    [Fact]
    public void HiddenMotionDoesNotShow()
    {
        using var stage = Open();
        _ = stage.Box(Vector3.Zero, new Vector3(1f, 1f, 0.1f));
        var hidden = stage.Box(new Vector3(0f, 0f, -0.5f), new Vector3(3f, 0.4f, 0.1f));
        _ = stage.Frame(2);

        hidden.Position += new Vector3(0.2f, 0f, 0f);

        Assert.Equal((0, 0), stage.Motion(middle, middle));
        Assert.True(stage.Scene.At(middle + 40, middle).R > 40);
    }

    /// <summary>A joint that turns moves the vertices it carries and no others.</summary>
    [Fact]
    public void PosedVerticesHaveMotion()
    {
        using var stage = Open();
        using var rig = new SkinnedModelRig();
        using var strip = stage.Upload(SkinnedModelRig.Strip());
        var component = rig.AddStrip(stage.Scene.Root, strip, Vector3.Zero, 3f);
        _ = stage.Frame(3);
        Assert.Equal((0, 0), stage.Motion(middle + 30, middle));

        SkinnedModelRig.Joint(component, 1).Position = new Vector3(0f, 0.04f, 0f);
        var posed = stage.Motion(middle + 30, middle);
        Assert.True(posed is { Across: 0, Along: > 40 }, $"posed: {posed}");
        Assert.Equal(0, stage.Scene.At(middle - 30, middle).G);
        Assert.Equal((0, 0), stage.Motion(middle + 30, middle));
    }

    /// <summary>One edited instance of a batch moves alone, and new instances do not move.</summary>
    [Fact]
    public void EditedInstancesHaveMotion()
    {
        using var stage = Open();
        var node = new Node { Parent = stage.Scene.Root };
        var component = new InstancedModelComponent
        {
            Model = new AssetReference<ModelAsset>(Guid.NewGuid()),
            Instances =
            [
                new MeshInstance(new Transform { Position = new Vector3(-0.8f, 0f, 0f), Scale = new Vector3(0.6f) }),
                new MeshInstance(new Transform { Position = new Vector3(0.8f, 0f, 0f), Scale = new Vector3(0.6f) }),
            ],
        };
        node.AddComponent(component);
        stage.Scene.Root.Children.Add(node);
        stage.Awake(node);
        _ = stage.Frame(2);

        component.SetInstance(1, component[1] with
        {
            Transform = component[1].Transform with { Position = new Vector3(0.9f, 0f, 0f) },
        });
        var edited = stage.Motion(middle + 28, middle);
        Assert.True(edited is { Across: > 40, Along: 0 }, $"edited: {edited}");
        Assert.Equal(0, stage.Scene.At(middle - 26, middle).R);
        Assert.Equal((0, 0), stage.Motion(middle + 28, middle));

        component.AddInstance(new MeshInstance(Transform.Identity));
        Assert.Equal((0, 0), stage.Motion(middle + 28, middle));
    }

    /// <summary>
    /// A comb of thin bars that crosses a still view looks like the same comb at rest there, and nothing stays behind it.
    /// </summary>
    [Fact]
    public void MovingDetailStaysSharpAndLeavesNoTrail()
    {
        using var stage = Open();
        stage.Settings.TemporalAntialiasing = true;
        for (var i = 0; i < 8; i++)
        {
            _ = stage.Box(new Vector3(-1.4f + (i * 0.16f), 0.02f * i, 0f), new Vector3(0.08f, 0.8f, 0.02f));
        }

        _ = stage.Frame(20);
        for (var frame = 0; frame < 24; frame++)
        {
            foreach (var bar in stage.Scene.Root.Children)
            {
                bar.Position += new Vector3(0.043f, 0f, 0f);
            }

            _ = stage.Frame();
        }

        var moving = stage.Frame(0);
        var behind = stage.Scene.At(middle - 40, middle);
        stage.Scene.Shot("moving");
        var settled = stage.Frame(40);
        stage.Scene.Shot("settled");
        double difference = 0, contrast = 0;
        for (var i = 1; i < settled.Length; i += 4)
        {
            difference += Math.Abs(moving[i] - settled[i]);
            contrast += settled[i];
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{difference / contrast:P1} off, {behind} behind");
        // Following only the camera misplaces 63%.
        Assert.True(difference / contrast < 0.25, $"{difference / contrast:P1} of the light is misplaced");
        Assert.Equal(0, behind.G);
    }
}
