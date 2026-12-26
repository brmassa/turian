namespace Turian.Engine.Core;

/// <summary>
/// Manages rendering operations, including initializing the renderer, handling render systems, and rendering frames.
/// </summary>
/// <remarks>
/// Initializes the renderer manager with the specified surface host, Vulkan context, and logger.
/// </remarks>
/// <param name="surfaceHost">The host responsible for the rendering surface.</param>
/// <param name="vulkan">The Vulkan context used for rendering.</param>
/// <param name="assets">The asset database materials and textures are read from.</param>
/// <param name="logger">The logger for recording initialization steps.</param>
public class RendererManager(ISurfaceHost surfaceHost, Vulkan vulkan, AssetDatabase assets, ILogger logger)
    : IDisposable
{
    // set to true to force FIFO swapping
    const bool useFifo = false;

    /// <summary>
    /// The Renderer used
    /// </summary>
    public Renderer Renderer { get; private set; } = null!;

    /// <summary>
    /// Gets or sets the delegate for custom rendering operations.
    /// </summary>
    public delegate void OnRenderDelegate(FrameInfo frameInfo, ref GlobalUbo ubo);

    /// <summary>
    /// Render solids first
    /// </summary>
    public OnRenderDelegate? OnRender { get; set; }

    DescriptorSetLayout globalSetLayout = null!;
    DescriptorSet[] globalDescriptorSets = null!;
    readonly List<IRenderSystem> renderSystems = [];
    SceneRenderer scene = null!;
    WorldUiRenderSystem worldUiSystem = null!;
    OverlayRenderSystem overlayUiSystem = null!;

    /// <summary>Gets the submitted and culled submesh counts from the runtime's latest frame.</summary>
    public RenderCullingStats CullingStats => scene.Standard.CullingStats;

    /// <summary>Enables the optional GPU visibility Brick for the runtime view.</summary>
    public bool UseOcclusionCulling
    {
        get => scene.Standard.UseOcclusionCulling;
        set => scene.Standard.UseOcclusionCulling = value;
    }

    /// <summary>Gets counts from the latest completed visibility frame slot.</summary>
    public RenderCullingStats OcclusionStats => scene.Standard.OcclusionStats;
    DescriptorPool globalPool = null!;

    /// <summary>
    /// A texture composited over the frame after the scene, or <c>null</c> for none — the
    /// standalone runtime's screen-space GUI. The caller owns the texture's lifetime and
    /// re-supplies it each frame.
    /// </summary>
    public Texture? OverlayTexture
    {
        get => overlayUiSystem.Source;
        set => overlayUiSystem.Source = value;
    }

    /// <summary>Gets or sets the source of world-space interface panels for the current scene.</summary>
    public Func<WorldUiFrame, IReadOnlyList<WorldUiQuad>>? WorldUiSource { get; set; }
    GlobalUbo[] ubos = null!;
    Buffer[] uboBuffers = null!;
    Buffer sboMeshTestBuffer = null!;
    SboMeshTest sboMeshTest = new();
    FrameInfo frameInfo;
    readonly ISurfaceHost surfaceHost = surfaceHost;
    readonly Vulkan vulkan = vulkan;
    readonly ILogger logger = logger;

    /// <summary>
    /// Initializes the renderer manager, including the renderer, descriptor pool, UBO buffers, and render systems.
    /// </summary>
    public void Initialize()
    {
        var frames = (uint)SwapChain.MaxFramesInFlight;
        InitializeRenderer();
        InitializeDescriptorPool(frames);
        InitializeUboBuffers(frames);
        InitializeTestBuffer();
        InitializeGlobalSetLayout(frames);
        scene = new SceneRenderer(vulkan, assets, globalSetLayout, Renderer.SwapChainRenderPass,
            SwapChain.MaxFramesInFlight);
        InitializeRenderSystems();
    }

    /// <summary>
    /// Renders a frame using the specified delta time, camera, and scene node.
    /// </summary>
    /// <param name="deltaTime">The time elapsed since the last frame.</param>
    /// <param name="camera">The camera used for rendering the scene.</param>
    /// <param name="node">The root node of the scene to render.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="camera"/> or <paramref name="node"/> is null.</exception>
    public void Render(double deltaTime, ICamera camera, Node node)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(node);
        if (camera is CameraComponent { Node: null })
        {
            return;
        }
        var target = RenderStatisticsTargets.Find(node);
        scene.Standard.CollectStatistics = target is not null;
        var measurement = new RenderFrameMeasurement(target is not null);
        var swapChain = Renderer.SwapChain;
        var quads = WorldUiSource?.Invoke(new WorldUiFrame(camera, swapChain.Width, swapChain.Height, (float)deltaTime));
        if (camera is CameraComponent { Node: null })
        {
            return;
        }
        var commandBuffer = Renderer.BeginFrame();
        if (commandBuffer is null)
        {
            return;
        }

        worldUiSystem.Quads.Clear();
        if (quads is not null)
        {
            worldUiSystem.Quads.AddRange(quads);
        }
        RenderFrame(commandBuffer.Value, deltaTime, camera, node);
        RenderStatisticsTargets.Record(target, measurement.Complete(scene.Standard.FrameStats));
    }

    void RenderFrame(CommandBuffer commandBuffer, double deltaTime, ICamera camera, Node node)
    {
        var frameIndex = Renderer.FrameIndex;
        frameInfo = new()
        {
            FrameIndex = frameIndex,
            FrameTime = (float)deltaTime,
            CommandBuffer = commandBuffer,
            Camera = camera,
            GlobalDescriptorSet = globalDescriptorSets[frameIndex],
            Root = node,
            ViewportWidth = Renderer.SwapChain.Width,
            ViewportHeight = Renderer.SwapChain.Height,
        };

        var ubo = ubos[frameIndex];
        ubo.Update(
            camera.GetProjectionMatrix(),
            camera.GetViewMatrix(),
            new Vector4(camera.Front, 0)
        );
        // Gathering fills the light slots, so it runs before the upload or lights reach the GPU late.
        scene.Prepare(frameInfo, ubo);
        PrepareSystems(ubo);
        uboBuffers[frameIndex].WriteBytesToBuffer(ubo.AsBytes());
        RecordBeforeRenderPass();

        var swapChain = Renderer.SwapChain;
        var image = Renderer.ImageIndex;
        scene.RecordScene(frameInfo, swapChain.GetDepthImages()[image], swapChain.GetDepthImageViews()[image]);

        var background = CameraBackground(camera);
        Renderer.BeginSwapChainRenderPass(commandBuffer, background);
        scene.RecordComposite(commandBuffer, background ?? Renderer.DefaultClearColor);
        if (OnRender is not null)
        {
            OnRender(frameInfo, ref ubos[frameIndex]);
        }

        Renderer.EndSwapChainRenderPass(commandBuffer);
        Renderer.EndFrame();
    }

    /// <summary>Uses an authored camera background when the camera exposes one.</summary>
    internal static Vector4? CameraBackground(ICamera camera) =>
        camera is CameraComponent component ? (Vector4)component.BackgroundColor : null;

    void PrepareSystems(GlobalUbo ubo)
    {
        foreach (var system in renderSystems)
        {
            system.Prepare(frameInfo, ubo);
        }
    }

    void RecordBeforeRenderPass()
    {
        foreach (var system in renderSystems)
        {
            system.RecordBeforeRenderPass(frameInfo);
        }
    }

    /// <summary>
    /// Disposes of resources used by the renderer manager.
    /// </summary>
    public void Dispose()
    {
        Renderer.RenderPassChanged -= RebuildRenderSystems;
        // Disposing the renderer waits for the device, so the scene's resources are idle after it.
        Renderer.Dispose();
        scene.Dispose();
        globalSetLayout.Dispose();
        globalPool.Dispose();
        sboMeshTestBuffer.Dispose();
        DisposeRenderSystems();

        GC.SuppressFinalize(this);
    }

    void DisposeRenderSystems()
    {
        foreach (var item in renderSystems)
        {
            OnRender -= item.Render;
            item.Dispose();
        }

        renderSystems.Clear();
    }

    // Pipelines are built against the swap chain's render pass, so a new image or depth format needs new ones.
    void RebuildRenderSystems()
    {
        var overlay = OverlayTexture;
        DisposeRenderSystems();
        scene.SetHostPass(Renderer.SwapChainRenderPass);
        InitializeRenderSystems();
        OverlayTexture = overlay;
    }

    void InitializeTestBuffer()
    {
        // this should be a Uniform Buffer, but wanted to show how Storage Buffers can work
        // with a mesh shader, you can feed in any kind of information in any format
        // there's no direct mapping/binding to vertex info, sky's the limit!
        sboMeshTestBuffer = new Buffer(
            vulkan,
            SboMeshTest.SizeOf(),
            1,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );
        _ = sboMeshTestBuffer.Map();
        sboMeshTestBuffer.WriteToBuffer(sboMeshTest);
    }

    void InitializeGlobalSetLayout(uint frames)
    {
        var shaderuse = ShaderStages.GlobalSet(vulkan.Device.SupportsMeshShaders);
        globalSetLayout = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device)
            .AddBinding(0, DescriptorType.UniformBuffer, shaderuse)
            .AddBinding(1, DescriptorType.StorageBuffer, shaderuse)
            .Build();

        globalDescriptorSets = new DescriptorSet[frames];
        for (var i = 0; i < globalDescriptorSets.Length; i++)
        {
            _ = new DescriptorSetWriter(vulkan.Vk, vulkan.Device, globalSetLayout)
                .WriteBuffer(1, sboMeshTestBuffer.DescriptorInfo())
                .WriteBuffer(0, uboBuffers[i].DescriptorInfo())
                .Build(
                    globalPool,
                    globalSetLayout.GetDescriptorSetLayout(),
                    ref globalDescriptorSets[i]
                );
        }
        logger.Lap("run", "got globalDescriptorSets");
    }

    void InitializeRenderSystems()
    {
        renderSystems.Add(
            new MeshRenderSystem(
                vulkan,
                Renderer.SwapChainRenderPass,
                globalSetLayout.GetDescriptorSetLayout()
            )
        );

        renderSystems.Add(new WorldGraphicsRenderSystem(vulkan, assets, Renderer.SwapChainRenderPass, globalSetLayout));
        worldUiSystem = new WorldUiRenderSystem(vulkan, Renderer.SwapChainRenderPass, globalSetLayout);
        renderSystems.Add(worldUiSystem);
        overlayUiSystem = new OverlayRenderSystem(vulkan, Renderer.SwapChainRenderPass);
        renderSystems.Add(overlayUiSystem);

        foreach (var item in renderSystems)
        {
            OnRender += item.Render;
        }

        logger.Lap("run", "got render systems");
    }

    void InitializeUboBuffers(uint frames)
    {
        ubos = new GlobalUbo[frames];
        uboBuffers = new Buffer[frames];
        OnChangeLights();
        logger.Lap("run", "initialized ubo buffers");
    }

    void InitializeDescriptorPool(uint frames)
    {
        globalPool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device)
            .SetMaxSets(frames)
            .AddPoolSize(DescriptorType.UniformBuffer, frames)
            .AddPoolSize(DescriptorType.StorageBuffer, 10)
            .Build();
        logger.Lap("startup", "global descriptor pool created");
    }

    void InitializeRenderer()
    {
        // A phone paces itself to the display: rendering faster only costs heat and battery.
        Renderer = new Renderer(vulkan.Vk, vulkan.Device, surfaceHost, useFifo || OperatingSystem.IsAndroid());
        Renderer.Initialize();
        Renderer.RenderPassChanged += RebuildRenderSystems;
        logger.Lap("startup", "got renderer");
    }

    void OnChangeLights()
    {
        var frames = SwapChain.MaxFramesInFlight;

        for (var i = 0; i < frames; i++)
        {
            ubos[i] = new GlobalUbo();
            uboBuffers[i] = new(
                vulkan,
                ubos[i].SizeOf,
                1,
                BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
            );
            _ = uboBuffers[i].Map();
        }
    }
}
