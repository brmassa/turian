namespace Turian.Engine.Core;

/// <summary>
/// The image-based and probe lighting of a frame: the environment cube, the sky behind the scene, reflection probes and
/// irradiance volumes. With global illumination off only the environment remains.
/// </summary>
sealed class ProbePass : IDisposable
{
    const uint ProbeSize = 128;
    const uint HighProbeSize = 256;

    // Captures wait for the model count to stand still, but a model that never loads does not hold them forever.
    const int SettleFrames = 2;
    const int GiveUpFrames = 120;

    readonly Vulkan vulkan;
    readonly LightingSet lightingSet;
    readonly ProbeCubeFilter filter;
    readonly EnvironmentMap environment;
    readonly EnvironmentSky sky;
    readonly ReflectionProbeRenderer reflections;
    readonly IrradianceVolumeRenderer irradiance;
    Node? root;
    ProbeCube? shownSky;
    int casters = -1;
    int stableFrames;
    bool showBackground;

    /// <summary>Creates what the pass needs for the frame slots in flight.</summary>
    public ProbePass(Vulkan vulkan, LightingSet lighting, int slots)
    {
        this.vulkan = vulkan;
        lightingSet = lighting;
        filter = new ProbeCubeFilter(vulkan);
        environment = new EnvironmentMap(vulkan, filter);
        sky = new EnvironmentSky(vulkan, filter.Sampler);
        reflections = new ReflectionProbeRenderer(vulkan, filter, sky);
        irradiance = new IrradianceVolumeRenderer(vulkan, lighting, sky, slots);
    }

    /// <summary>The last <see cref="Record"/> recorded capture or filter work.</summary>
    public bool Recorded { get; private set; }

    /// <summary>Plans this frame's captures and describes the probes in the lighting block.</summary>
    public void Prepare(SceneFrame frame, ref LightingUbo lighting)
    {
        var standard = frame.Standard;
        var quality = frame.Quality.GlobalIllumination;
        var size = quality == RenderQuality.High ? HighProbeSize : ProbeSize;
        // The probes' filter writes into the array that is about to be replaced.
        if (environment.Array is { } old && old.Extent.Width != size)
        {
            reflections.Release();
        }

        if (environment.Prepare(standard.Environment, standard.Assets, size))
        {
            lightingSet.Set(LightingBinding.EnvironmentMaps, environment.Array!.View);
            lightingSet.Invalidate();
        }

        if (!ReferenceEquals(shownSky, environment.Sky))
        {
            shownSky = environment.Sky;
            sky.SetSource(shownSky!.Image.View);
        }

        showBackground = standard.Environment is { ShowBackground: true };
        lighting.Environment.X = environment.Intensity;
        if (!ReferenceEquals(root, frame.Info.Root))
        {
            root = frame.Info.Root;
            casters = -1;
            reflections.Release();
        }

        var (loaded, pending) = standard.CountModels();
        stableFrames = loaded == casters ? stableFrames + 1 : 0;
        casters = loaded;

        if (quality == RenderQuality.Off)
        {
            reflections.Release();
            irradiance.Release();
            return;
        }

        // Without geometry every probe would see what the environment already provides.
        // The automatic volume waits for a light or an environment to bounce, so a bare preview is final at once.
        var bare = standard.IrradianceVolumes.Count == 0 && standard.Lights.Count == 0 && standard.Environment is null;
        if (bare || (loaded == 0 && pending == 0))
        {
            irradiance.Release();
        }
        else
        {
            irradiance.Prepare(frame, environment.Version, ref lighting);
        }

        var settled = (pending == 0 && stableFrames >= SettleFrames) || stableFrames >= GiveUpFrames;
        reflections.Prepare(standard.ReflectionProbes, environment.Array!, frame.Camera.Position, loaded, settled,
            irradiance.Warm, ref lighting);
    }

    /// <summary>Records the captures and filters, after the shadow maps.</summary>
    public void Record(SceneFrame frame)
    {
        Recorded = environment.Record(frame.Info.CommandBuffer);
        if (frame.Quality.GlobalIllumination != RenderQuality.Off)
        {
            Recorded |= irradiance.Record(frame, environment.Intensity);
            Recorded |= reflections.Record(frame, environment.Intensity);
        }
    }

    /// <summary>Draws the sky inside the main pass, after opaque and before blended surfaces.</summary>
    public void RecordSky(SceneFrame frame)
    {
        if (!showBackground)
        {
            return;
        }

        var commandBuffer = frame.Info.CommandBuffer;
        sky.Record(commandBuffer, ScenePass.Scene, frame.ViewProjection, environment.Intensity);
        frame.Standard.RestoreMainState(commandBuffer, frame.Info.GlobalDescriptorSet,
            frame.Lighting.Camera(frame.Slot));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        irradiance.Dispose();
        reflections.Dispose();
        sky.Dispose();
        environment.Dispose();
        filter.Dispose();
    }
}
