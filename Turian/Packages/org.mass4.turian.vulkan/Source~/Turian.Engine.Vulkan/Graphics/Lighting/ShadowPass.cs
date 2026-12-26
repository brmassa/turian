namespace Turian.Engine.Core;

/// <summary>
/// Renders the shadow maps of one directional light (camera cascades and the capture one) and of up to four point-light
/// cubes, and describes them in the lighting block.
/// </summary>
sealed class ShadowPass : IDisposable
{
    const int CaptureLayer = ShadowCascades.Count;
    const int PointSlots = 10;
    const float PointNearPlane = 0.05f;
    const uint MaxPointSize = (uint)ShadowResolution.High;
    // Casters with a smaller radius than this, in texels, leave no visible shadow.
    const float MinCasterTexels = 1.5f;

    readonly Vulkan vulkan;
    readonly LightingSet lighting;
    readonly ShadowCascade[] cascades = new ShadowCascade[CaptureLayer + 1];
    readonly (Vector3 Position, float Intensity, bool CastsShadows)[] points = new (Vector3, float, bool)[PointSlots];
    readonly LightComponent[] pointLights = new LightComponent[PointSlots];
    readonly int[] cubeSlots = new int[ShadowCascades.MaxShadowedPointLights];
    readonly Drawn[] drawnCascades = new Drawn[CaptureLayer + 1];
    readonly Drawn[] drawnFaces = new Drawn[ShadowCascades.MaxShadowedPointLights * CubeFaces.Count];
    readonly ShadowMapCache cascadeCache;
    readonly ShadowMapCache cubeCache;
    readonly uint maxSize;
    readonly uint maxCubeSize;
    GpuImage? cascadeMaps;
    GpuImage? cubeMaps;
    int cascadeCount;
    bool capture;
    int cubeCount;

    // What a layer holds: nothing when the image is null.
    record struct Drawn(GpuImage? Image, Matrix4x4 ViewProjection);

    /// <summary>Creates what the pass needs for the frame slots in flight.</summary>
    public ShadowPass(Vulkan vulkan, LightingSet lighting, int slots)
    {
        this.vulkan = vulkan;
        this.lighting = lighting;
        cascadeCache = new ShadowMapCache(vulkan, lighting, ImageViewType.Type2DArray);
        cubeCache = new ShadowMapCache(vulkan, lighting, ImageViewType.TypeCubeArray);
        var limits = vulkan.Device.GetProperties().Limits;
        maxSize = limits.MaxImageDimension2D;
        maxCubeSize = Math.Min(limits.MaxImageDimensionCube, MaxPointSize);
    }

    /// <summary>Plans this frame's shadow views and describes them in the lighting block.</summary>
    public void Prepare(SceneFrame frame, ref LightingUbo block)
    {
        cascadeCount = 0;
        capture = false;
        cubeCount = 0;
        var quality = frame.Quality.Shadows;
        if (quality == RenderQuality.Off)
        {
            lighting.Set(LightingBinding.CascadeMaps, default);
            lighting.Set(LightingBinding.PointShadowMaps, default);
            cascadeCache.Clear();
            cubeCache.Clear();
            return;
        }

        var (sun, sunSlot, pointCount) = GatherLights(frame);
        var cascadeDefault = quality == RenderQuality.Low ? 1024u : 2048u;
        var cascadeSize = Math.Min(sun is null ? cascadeDefault : Size(sun, cascadeDefault), maxSize);
        var cubeDefault = quality switch
        {
            RenderQuality.Low => 256u,
            RenderQuality.Medium => 512u,
            _ => 1024u,
        };

        if (sun is not null && frame.Quality.ShadowDistance > 0f)
        {
            PrepareDirectional(frame, ref block, sun, sunSlot, cascadeSize);
        }

        var cubeSize = PreparePoints(frame, ref block, pointCount, cubeDefault);
        cascadeCache.Trim();
        cubeCache.Trim();
        lighting.Set(LightingBinding.CascadeMaps, cascadeCount > 0 ? cascadeMaps!.View : default);
        lighting.Set(LightingBinding.PointShadowMaps, cubeCount > 0 ? cubeMaps!.View : default);
        // A layer nobody keeps up to date must be drawn again when it returns.
        for (var i = 0; i < drawnCascades.Length; i++)
        {
            if (cascadeCount == 0 || !Renders(i))
            {
                drawnCascades[i] = default;
            }
        }

        drawnFaces.AsSpan(cubeCount * CubeFaces.Count).Clear();
        block.ShadowMaps = new Vector4(1f / cascadeSize, 1f / cubeSize, PointNearPlane, 0f);
    }

    /// <summary>Redraws the layers of the shadow maps that changed, before anything samples them.</summary>
    public void Record(SceneFrame frame)
    {
        var drawn = 0;
        var writing = false;
        for (var i = 0; cascadeCount > 0 && i < cascades.Length; i++)
        {
            if (!Renders(i))
            {
                continue;
            }

            var cascade = cascades[i];
            var view = cascade.View;
            var front = -new Vector3(view.M13, view.M23, view.M33);
            var sceneView = new SceneView(view, cascade.Projection, frame.Camera.Position, front,
                new Rect2D(default, cascadeMaps!.Extent), keepNearGeometry: true, MinCasterTexels);
            drawn += Refresh(frame, cascadeMaps, i, sceneView, ref drawnCascades[i], ref writing);
        }

        if (writing)
        {
            EndWrites(frame.Info.CommandBuffer, cascadeMaps!);
        }

        writing = false;
        for (var cube = 0; cube < cubeCount; cube++)
        {
            var (position, intensity, _) = points[cubeSlots[cube]];
            var projection = CubeFaces.Projection(PointNearPlane, ShadowCascades.PointFarPlane(intensity));
            for (var face = 0; face < CubeFaces.Count; face++)
            {
                var layer = cube * CubeFaces.Count + face;
                var sceneView = new SceneView(CubeFaces.View(position, face), projection, position,
                    CubeFaces.Forward(face), new Rect2D(default, cubeMaps!.Extent), minPixels: MinCasterTexels);
                drawn += Refresh(frame, cubeMaps, layer, sceneView, ref drawnFaces[layer], ref writing);
            }
        }

        if (writing)
        {
            EndWrites(frame.Info.CommandBuffer, cubeMaps!);
        }

        frame.Standard.ForgetCasterChanges();
        frame.Standard.ShadowLayersDrawn = drawn;
    }

    // Draws a layer unless it still shows what the view would; returns the layers drawn.
    int Refresh(SceneFrame frame, GpuImage map, int layer, in SceneView view, ref Drawn drawn, ref bool writing)
    {
        var wanted = new Drawn(map, view.View * view.Projection);
        if (drawn == wanted && !frame.Standard.CastersChanged(view))
        {
            return 0;
        }

        if (!writing)
        {
            // The barrier keeps the layers that are not redrawn.
            BeginWrites(frame.Info.CommandBuffer, map);
            writing = true;
        }

        Draw(frame, map, layer, view);
        drawn = wanted;
        return 1;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        cascadeCache.Dispose();
        cubeCache.Dispose();
    }

    bool Renders(int layer) => layer < cascadeCount || (layer == CaptureLayer && capture);

    static uint Size(LightComponent light, uint automatic) =>
        light.ShadowResolution == ShadowResolution.Automatic ? automatic : (uint)light.ShadowResolution;

    // Slots follow the order StandardRenderSystem.UpdateLights fills the global UBO in.
    (LightComponent? Sun, int SunSlot, int Points) GatherLights(SceneFrame frame)
    {
        LightComponent? sun = null;
        var sunSlot = -1;
        var directional = 0;
        var point = 0;
        for (var i = 0; i < frame.Lights.Count; i++)
        {
            var light = frame.Lights[i];
            if (light.Node is not { } node)
            {
                continue;
            }

            if (light.Type == LightType.Directional)
            {
                if (sun is null && directional < frame.Ubo.DirectionalCount && light.CastShadows
                    && light.Intensity > 0f)
                {
                    (sun, sunSlot) = (light, directional);
                }

                directional++;
            }
            else if (point < PointSlots)
            {
                points[point] = (node.GlobalTransform.Position, light.Intensity, light.CastShadows);
                pointLights[point++] = light;
            }
        }

        return (sun, sunSlot, point);
    }

    void PrepareDirectional(SceneFrame frame, ref LightingUbo block, LightComponent sun, int slot, uint size)
    {
        var direction = sun.Node!.GlobalTransform.Forward;
        var distance = frame.Quality.ShadowDistance;
        var camera = frame.Camera;
        cascadeCount = sun.ShadowCascades;
        ShadowCascades.Fit(camera.View, camera.Projection, direction, distance, (int)size,
            cascades.AsSpan(0, cascadeCount));
        if (frame.Quality.GlobalIllumination != RenderQuality.Off)
        {
            cascades[CaptureLayer] = ShadowCascades.FitSphere(camera.Position, distance, direction, (int)size);
            capture = true;
        }

        cascadeMaps = cascadeCache.Get(size, CaptureLayer + 1);
        for (var i = 0; i < cascades.Length; i++)
        {
            if (!Renders(i))
            {
                continue;
            }

            var cascade = cascades[i];
            block.CascadeMatrices[i] = cascade.View * cascade.Projection;
            block.CascadeInfo[i] = new Vector4(cascade.TexelSize, cascade.DepthRange, 1f, 0f);
        }

        // Only the highest quality searches for blockers; a zero angle keeps the filter at its fixed width.
        var tangent = frame.Quality.Shadows == RenderQuality.High
            ? MathF.Tan(Math.Clamp(sun.SourceSize, 0f, 90f) * (MathF.PI / 360f))
            : 0f;
        block.DirectionalShadow = new Vector4(slot, sun.ShadowBias, tangent, distance);
    }

    // Returns the size of the cubes, which one array makes common to every shadowed point light.
    uint PreparePoints(SceneFrame frame, ref LightingUbo block, int pointCount, uint automatic)
    {
        cubeCount = ShadowCascades.SelectPointLights(points.AsSpan(0, pointCount), frame.Camera.Position, cubeSlots);
        if (cubeCount == 0)
        {
            return automatic;
        }

        // Slot order, so lights that trade places by distance keep their cubes.
        cubeSlots.AsSpan(0, cubeCount).Sort();

        // shortcut: the largest request sizes every cube, use an array per size if one light's cost shows.
        var size = 0u;
        for (var cube = 0; cube < cubeCount; cube++)
        {
            size = Math.Max(size, Size(pointLights[cubeSlots[cube]], automatic));
        }

        size = Math.Min(size, maxCubeSize);
        cubeMaps = cubeCache.Get(size, (uint)(cubeCount * CubeFaces.Count));
        for (var cube = 0; cube < cubeCount; cube++)
        {
            var slot = cubeSlots[cube];
            var light = pointLights[slot];
            block.PointShadows[slot] = new Vector4(cube, ShadowCascades.PointFarPlane(light.Intensity),
                light.ShadowBias, light.SourceSize);
        }

        return size;
    }

    void Draw(SceneFrame frame, GpuImage map, int layer, in SceneView view)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        var global = frame.Views.Add(view, frame.Ubo);
        DynamicRendering.Begin(vulkan.Vk, commandBuffer, map.Extent, default, map.LayerView((uint)layer));
        frame.Standard.RecordView(commandBuffer, frame.Slot, view, ScenePass.Shadow, global, default);
        vulkan.Vk.CmdEndRendering(commandBuffer);
    }

    static void BeginWrites(CommandBuffer commandBuffer, GpuImage map) =>
        map.Transition(commandBuffer, ImageLayout.DepthStencilAttachmentOptimal,
            PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
            AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.DepthStencilAttachmentWriteBit);

    static void EndWrites(CommandBuffer commandBuffer, GpuImage map) =>
        map.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderSampledReadBit);
}
