namespace Turian.Engine.Core;

/// <summary>
/// Per-viewer rendering service for the editor's Scene View panel.
/// One instance per open panel. All instances share the process-wide <see cref="Vulkan"/> device.
///
/// Ownership model:
///   - Shared (singleton): <see cref="Vulkan"/> (VkInstance, VkDevice, queues)
///   - Per-viewer (owned here): <see cref="OffscreenFrameTarget"/>, render systems,
///     descriptor resources, UBO buffers, <see cref="EditorCamera"/>
///
/// The editor overlay root — for future overlays (grid, sky, etc.) — is a separate
/// <see cref="Node"/> tree owned here, never part of any SceneManager scene, never serialized.
/// </summary>
public sealed class SceneViewerService : IDisposable
{
    /// <summary>The editor camera for this viewer. Not a scene node — never serialized.</summary>
    public EditorCamera Camera { get; }

    /// <summary>Gets or sets the linear RGBA color used wherever the scene draws no geometry.</summary>
    public Vector4 ClearColor { get; set; } = new(0.39f, 0.58f, 0.93f, 1f);

    /// <summary>Current render width.</summary>
    public uint Width => frameTarget.Width;

    /// <summary>Current render height.</summary>
    public uint Height => frameTarget.Height;

    /// <summary>Width of the pixels <see cref="CopyPixels"/> returns; never above <see cref="Width"/>.</summary>
    public uint OutputWidth => frameTarget.OutputWidth;

    /// <summary>Height of the pixels <see cref="CopyPixels"/> returns; never above <see cref="Height"/>.</summary>
    public uint OutputHeight => frameTarget.OutputHeight;

    /// <summary>
    /// Sets the readback size, applied on the GPU after the frame is complete. The render size, cameras and UI layout
    /// are unchanged; each side clamps to the render size and 0 means the render size.
    /// </summary>
    /// <param name="width">The output width in pixels, or 0 for the render width.</param>
    /// <param name="height">The output height in pixels, or 0 for the render height.</param>
    public void SetOutputSize(uint width, uint height)
    {
        var (previousWidth, previousHeight) = (OutputWidth, OutputHeight);
        frameTarget.SetOutputSize(width, height);
        FrameRendered &= previousWidth == OutputWidth && previousHeight == OutputHeight;
    }

    /// <summary>Whether the last <see cref="Render"/> submitted a frame that can be copied.</summary>
    public bool FrameRendered { get; private set; }

    /// <summary>
    /// The editor-only overlay scene root. Add editor-only nodes here (grid, sky, etc.).
    /// Never shown in the SceneTree panel. Never passed to SceneManager. Never serialized.
    /// </summary>
    public Node EditorOverlayRoot { get; } = new Node { Name = "__EditorOverlay" };

    /// <summary>
    /// The immediate-mode gizmo API exposed to draw calls during <see cref="Render"/>.
    /// The buffer is cleared automatically at the start of each frame.
    /// </summary>
    public Gizmos Gizmos { get; } = new();

    /// <summary>
    /// Called after the gizmo lists are cleared and before the gizmo render passes consume them.
    /// Populate <see cref="Gizmos"/> here.
    /// </summary>
    public Action<Gizmos>? OnPopulateGizmos { get; set; }

    /// <summary>Optional filter applied to nodes rendered by this viewer.</summary>
    public Func<Node, bool>? NodeFilter { get; set; }

    /// <summary>An extra hierarchy drawn with the scene and never part of it, such as a drag preview.</summary>
    public Node? PreviewRoot { get; set; }

    /// <summary>A material drawn in place of a component's own, never written to the scene, such as a drag preview.</summary>
    public MaterialOverride? MaterialOverride { get; set; }

    readonly Vulkan vulkan;
    readonly AssetDatabase assets;
    readonly OffscreenFrameTarget frameTarget;
    DescriptorPool globalPool = null!;
    DescriptorSetLayout globalSetLayout = null!;
    DescriptorSet globalDescriptorSet;
    GlobalUbo ubo = null!;
    Buffer uboBuffer = null!;
    Buffer sboBuffer = null!;
    SboMeshTest sboMeshTest = new();
    SceneRenderer scene = null!;
    IRenderSystem meshSystem = null!;
    GizmoRenderSystem gizmoSystem = null!;
    WorldUiRenderSystem worldUiSystem = null!;
    WorldGraphicsRenderSystem worldGraphicsSystem = null!;
    OverlayRenderSystem overlayUiSystem = null!;

    /// <summary>The shadow map layers this viewer's latest frame had to draw.</summary>
    internal int ShadowLayersDrawn => scene.Standard.ShadowLayersDrawn;

    /// <summary>Gets the submitted and culled submesh counts from this viewer's latest frame.</summary>
    public RenderCullingStats CullingStats => scene.Standard.CullingStats;

    /// <summary>Enables CPU scopes, rendering-thread allocation accounting and standard geometry counters.</summary>
    public bool CollectStatistics
    {
        get => scene.Standard.CollectStatistics;
        set => scene.Standard.CollectStatistics = value;
    }

    /// <summary>The lighting term this view shows instead of the lit result.</summary>
    public LightingDebugView DebugView
    {
        get => scene.DebugView;
        set => scene.DebugView = value;
    }

    /// <summary>The named GPU phases of the last timed frame.</summary>
    internal ReadOnlySpan<GpuPassTiming> GpuPasses =>
#if !TURIAN_NO_CPU_MARKERS
        frameTarget.GpuPasses;
#else
        [];
#endif

    /// <summary>Allows the active profiler to inspect GPU submissions from this viewer.</summary>
    public bool CaptureGpuSubmissions { get; set; }

    /// <summary>Statistics from the latest completed instrumented render call.</summary>
    public RenderFrameStats FrameStats { get; private set; }

    /// <summary>Enables the optional visibility Brick for this view.</summary>
    public bool UseOcclusionCulling
    {
        get => scene.Standard.UseOcclusionCulling;
        set => scene.Standard.UseOcclusionCulling = value;
    }

    /// <summary>The factory to use for this view, or null to discover a loaded Brick.</summary>
    public IOcclusionCullingFactory? OcclusionCullingFactory
    {
        get => scene.Standard.OcclusionCullingFactory;
        set => scene.Standard.OcclusionCullingFactory = value;
    }

    /// <summary>Visibility counts from the last completed frame slot.</summary>
    public RenderCullingStats OcclusionStats => scene.Standard.OcclusionStats;

    /// <summary>Bytes allocated for optional visibility resources.</summary>
    public ulong OcclusionAllocatedBytes => scene.Standard.OcclusionAllocatedBytes;

    /// <summary>Gets or sets whether this viewer rejects submeshes outside its camera frustum.</summary>
    public bool UseFrustumCulling
    {
        get => scene.Standard.UseFrustumCulling;
        set => scene.Standard.UseFrustumCulling = value;
    }

    /// <summary>
    /// A texture composited over the rendered frame, after the scene and gizmos — the engine's
    /// screen-space GUI, or <c>null</c> for none. The caller owns the texture's lifetime.
    /// </summary>
    public Texture? OverlayTexture
    {
        get => overlayUiSystem.Source;
        set => overlayUiSystem.Source = value;
    }

    /// <summary>
    /// Produces the overlay texture for a frame from the target size and delta time, called once
    /// per <see cref="Render"/> before the pass. The screen-space GUI is wired here; leave it
    /// <c>null</c> to composite nothing. Whatever it returns is assigned to <see cref="OverlayTexture"/>.
    /// </summary>
    public Func<uint, uint, float, Texture?>? OverlaySource { get; set; }

    /// <summary>
    /// Produces the world-space UI panels to draw this frame — each a rasterized texture on a unit
    /// quad placed by a model matrix. Called once per <see cref="Render"/> before the pass. Leave it
    /// <c>null</c> to draw no world-space UI.
    /// </summary>
    public Func<WorldUiFrame, IReadOnlyList<WorldUiQuad>>? WorldUiSource { get; set; }

    /// <summary>
    /// Creates a new scene viewer service.
    /// </summary>
    /// <param name="vulkan">The shared headless Vulkan context (editor singleton).</param>
    /// <param name="assets">The asset database materials and textures are read from.</param>
    /// <param name="initialWidth">Initial viewport width in pixels.</param>
    /// <param name="initialHeight">Initial viewport height in pixels.</param>
    public SceneViewerService(Vulkan vulkan, AssetDatabase assets, uint initialWidth, uint initialHeight)
    {
        ArgumentNullException.ThrowIfNull(vulkan);
        ArgumentNullException.ThrowIfNull(assets);
        this.vulkan = vulkan;
        this.assets = assets;
        Camera = new EditorCamera();
        Camera.Resize(initialWidth, initialHeight);
        frameTarget = new OffscreenFrameTarget(vulkan.Vk, vulkan.Device, initialWidth, initialHeight);
        InitializeResources();
    }

    /// <summary>
    /// Renders one frame of <paramref name="sceneRoot"/> into the offscreen target.
    /// Call <see cref="CopyPixels"/> afterwards to read the result.
    /// </summary>
    /// <param name="sceneRoot">The root of the hierarchy to render.</param>
    /// <param name="deltaTime">The time elapsed since the previous frame, in seconds.</param>
    /// <param name="camera">
    /// The camera to render from. Defaults to this viewer's <see cref="Camera"/>; the Game panel
    /// passes the running scene's <see cref="CameraComponent"/> instead. The caller owns resizing
    /// any camera it supplies.
    /// </param>
    public void Render(Node sceneRoot, double deltaTime, ICamera? camera = null)
    {
        ArgumentNullException.ThrowIfNull(sceneRoot);

        var measurement = new RenderFrameMeasurement(CollectStatistics);
        FrameStats = default;
        FrameRendered = false;

        var activeCamera = camera ?? Camera;

        Gizmos.Clear();
        OnPopulateGizmos?.Invoke(Gizmos);

        if (OverlaySource is not null)
        {
#if !TURIAN_NO_CPU_MARKERS
            using var sample = Profiler.Sample("Overlay UI");
#endif
            OverlayTexture = OverlaySource(frameTarget.Width, frameTarget.Height, (float)deltaTime);
        }

        if (activeCamera is CameraComponent { Node: null })
        {
            return;
        }

        worldUiSystem.Quads.Clear();
        if (WorldUiSource is not null)
        {
#if !TURIAN_NO_CPU_MARKERS
            using var sample = Profiler.Sample("World UI");
#endif
            worldUiSystem.Quads.AddRange(WorldUiSource(
                new WorldUiFrame(activeCamera, frameTarget.Width, frameTarget.Height, (float)deltaTime)));
        }

        if (activeCamera is CameraComponent { Node: null })
        {
            worldUiSystem.Quads.Clear();
            return;
        }

        var cmd = frameTarget.BeginFrame(CaptureGpuSubmissions, CollectStatistics);
        if (cmd is null)
        {
            return;
        }

        var frameInfo = new FrameInfo
        {
            FrameIndex = 0,
            FrameTime = (float)deltaTime,
            CommandBuffer = cmd.Value,
            Camera = activeCamera,
            GlobalDescriptorSet = globalDescriptorSet,
            Root = sceneRoot,
            NodeFilter = NodeFilter,
            ExtraRoot = PreviewRoot,
            MaterialOverride = MaterialOverride,
            ViewportWidth = frameTarget.Width,
            ViewportHeight = frameTarget.Height,
        };

        ubo.Update(
            activeCamera.GetProjectionMatrix(),
            activeCamera.GetViewMatrix(),
            new Vector4(activeCamera.Front, 0));
        // Gathering fills the light slots, so it runs before the upload or lights reach the GPU a frame late.
        measurement.BeginPreparation();
#if !TURIAN_NO_CPU_MARKERS
        using (Profiler.Sample("Render Preparation"))
#endif
        {
            scene.Prepare(frameInfo, ubo);
            worldGraphicsSystem.Prepare(frameInfo, ubo);
            uboBuffer.WriteBytesToBuffer(ubo.AsBytes());
        }

        measurement.BeginSubmission();
#if !TURIAN_NO_CPU_MARKERS
        using (Profiler.Sample("Record and Submit"))
#endif
        {
            scene.RecordScene(frameInfo, frameTarget.DepthImage, frameTarget.DepthView,
                frameTarget.ActiveTimings);
            frameTarget.BeginRenderPass(cmd.Value, ClearColor);

            scene.RecordComposite(cmd.Value, ClearColor);
            meshSystem.Render(frameInfo, ref ubo);
            gizmoSystem.Render(frameInfo, ref ubo);
            worldGraphicsSystem.Render(frameInfo, ref ubo);
            worldUiSystem.Render(frameInfo, ref ubo);
            overlayUiSystem.Render(frameInfo, ref ubo);

            frameTarget.EndRenderPass(cmd.Value);
            frameTarget.EndFrame();
        }
        FrameStats = measurement.Complete(scene.Standard.FrameStats);
        if (CollectStatistics)
        {
            FrameStats = FrameStats with { Gpu = frameTarget.GpuTimings };
        }
        FrameRendered = true;
    }

    /// <summary>
    /// Copies the last rendered frame's BGRA8 pixels into <paramref name="destination"/> or clears the image area
    /// when no frame has completed. The span must be at least <c>OutputWidth * OutputHeight * 4</c> bytes.
    /// </summary>
    public void CopyPixels(Span<byte> destination)
    {
        if (FrameRendered)
        {
            frameTarget.CopyToSpan(destination);
            return;
        }

        var pixelBytes = checked((int)(OutputWidth * OutputHeight * 4));
        if (destination.Length < pixelBytes)
        {
            throw new ArgumentException("The destination is too small for the render target.", nameof(destination));
        }

        destination[..pixelBytes].Clear();
    }

    /// <summary>
    /// Positions the editor camera to look at <paramref name="target"/> from a sensible distance,
    /// keeping the camera's current Yaw/Pitch (so the viewing angle is preserved).
    /// </summary>
    public void FrameNode(Node target, float distance = 5f)
    {
        ArgumentNullException.ThrowIfNull(target);
        Camera.Position = target.GlobalTransform.Position - Camera.Front * distance;
    }

    /// <summary>
    /// Positions the editor camera to frame the given bounds, computing distance from the
    /// camera's FOV angle. Keeps the current Yaw/Pitch so the viewing angle is preserved.
    /// </summary>
    public void FrameBounds(Bounds bounds)
    {
        if (bounds.IsEmpty)
        {
            return;
        }

        var radius = bounds.Size.Length() * 0.5f;
        if (radius < 0.001f)
        {
            radius = 1f;
        }

        var distance = radius / MathF.Tan(Camera.FieldOfView * 0.5f);
        Camera.Position = bounds.Center - Camera.Front * distance;
        Camera.FarPlane = MathF.Max(Camera.FarPlane, (distance + radius * 2f) * 1.5f);
    }

    /// <summary>
    /// Resizes the viewport. Recreates the frame target; render systems are reused (render-pass-compatible).
    /// </summary>
    public void Resize(uint width, uint height)
    {
        if (width == Width && height == Height)
        {
            return;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);

        frameTarget.Resize(width, height);
        FrameRendered = false;
        Camera.Resize(width, height);

        // Render systems bind to the render pass handle, which is recreated on resize.
        // Recreate them so their pipelines point to the new render pass. The overlay texture is
        // re-supplied by the caller each frame, so it is not carried across.
        scene.SetHostPass(frameTarget.RenderPass);
        meshSystem.Dispose();
        gizmoSystem.Dispose();
        worldUiSystem.Dispose();
        worldGraphicsSystem.Dispose();
        overlayUiSystem.Dispose();
        InitializeRenderSystems();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);

        scene.Dispose();
        meshSystem.Dispose();
        gizmoSystem.Dispose();
        worldUiSystem.Dispose();
        worldGraphicsSystem.Dispose();
        overlayUiSystem.Dispose();
        globalSetLayout.Dispose();
        globalPool.Dispose();
        uboBuffer.Dispose();
        sboBuffer.Dispose();
        frameTarget.Dispose();
    }

    void InitializeResources()
    {
        InitializeDescriptorPool();
        InitializeUboBuffer();
        InitializeSboBuffer();
        InitializeGlobalSetLayout();
        InitializeRenderSystems();
    }

    void InitializeDescriptorPool()
    {
        globalPool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device)
            .SetMaxSets(1)
            .AddPoolSize(DescriptorType.UniformBuffer, 1)
            .AddPoolSize(DescriptorType.StorageBuffer, 10)
            .Build();
    }

    void InitializeUboBuffer()
    {
        ubo = new GlobalUbo();
        uboBuffer = new Buffer(
            vulkan,
            ubo.SizeOf,
            1,
            BufferUsageFlags.UniformBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _ = uboBuffer.Map();
    }

    void InitializeSboBuffer()
    {
        sboBuffer = new Buffer(
            vulkan,
            SboMeshTest.SizeOf(),
            1,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _ = sboBuffer.Map();
        sboBuffer.WriteToBuffer(sboMeshTest);
    }

    void InitializeGlobalSetLayout()
    {
        var stages = ShaderStages.GlobalSet(vulkan.Device.SupportsMeshShaders);

        globalSetLayout = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device)
            .AddBinding(0, DescriptorType.UniformBuffer, stages)
            .AddBinding(1, DescriptorType.StorageBuffer, stages)
            .Build();

        _ = new DescriptorSetWriter(vulkan.Vk, vulkan.Device, globalSetLayout)
            .WriteBuffer(0, uboBuffer.DescriptorInfo())
            .WriteBuffer(1, sboBuffer.DescriptorInfo())
            .Build(globalPool, globalSetLayout.GetDescriptorSetLayout(), ref globalDescriptorSet);
        scene = new SceneRenderer(vulkan, assets, globalSetLayout, frameTarget.RenderPass, 1);
    }

    void InitializeRenderSystems()
    {
        meshSystem = new MeshRenderSystem(
            vulkan, frameTarget.RenderPass, globalSetLayout.GetDescriptorSetLayout());
        gizmoSystem = new GizmoRenderSystem(
            vulkan, frameTarget.RenderPass, globalSetLayout.GetDescriptorSetLayout(), Gizmos);
        worldUiSystem = new WorldUiRenderSystem(vulkan, frameTarget.RenderPass, globalSetLayout);
        worldGraphicsSystem = new WorldGraphicsRenderSystem(vulkan, assets, frameTarget.RenderPass, globalSetLayout);
        overlayUiSystem = new OverlayRenderSystem(vulkan, frameTarget.RenderPass);
    }
}
