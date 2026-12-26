namespace Turian.Engine.Core;

/// <summary>
/// Keeps the cube slots of the reflection probes: which probe holds which, what needs capturing and what the lighting
/// block says about them. One probe is captured at a time, six faces at once or one face a frame for realtime ones.
/// </summary>
sealed class ReflectionProbeRenderer : IDisposable
{
    const int Probes = EnvironmentMap.Slots - 1;

    readonly Vulkan vulkan;
    readonly ProbeCubeFilter filter;
    readonly EnvironmentSky sky;
    readonly Slot[] slots = new Slot[Probes];
    readonly List<ReflectionProbeComponent> selected = [];
    readonly Comparison<ReflectionProbeComponent> nearer;
    ProbeCube? cube;
    GpuImage? depth;
    Vector3 eye;
    int job = -1;
    int firstFace;
    int lastFace;
    int realtimeSlot;
    int realtimeFace;

    struct Slot
    {
        public ReflectionProbeComponent? Probe;
        public bool Ready;
        public int Version;
        public Vector3 Center;
        public Vector3 Size;
        public int Casters;
        public bool SawLoad;
        public bool SawWarm;
    }

    public ReflectionProbeRenderer(Vulkan vulkan, ProbeCubeFilter filter, EnvironmentSky sky)
    {
        this.vulkan = vulkan;
        this.filter = filter;
        this.sky = sky;
        nearer = (a, b) => Vector3.DistanceSquared(a.Center, eye).CompareTo(Vector3.DistanceSquared(b.Center, eye));
    }

    /// <summary>Forgets every capture and drops the capture images.</summary>
    public void Release()
    {
        if (cube is not null)
        {
            _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        }

        cube?.Dispose();
        depth?.Dispose();
        (cube, depth) = (null, null);
        Array.Clear(slots);
        job = -1;
    }

    /// <summary>Picks this frame's capture and describes the captured probes in the lighting block.</summary>
    /// <param name="probes">The scene's probes.</param>
    /// <param name="array">The environment array.</param>
    /// <param name="camera">The camera position.</param>
    /// <param name="casters">The loaded models.</param>
    /// <param name="settled">The models have stopped changing, so a capture shows the scene.</param>
    /// <param name="warm">The irradiance volumes have filled, so a capture shows the indirect light.</param>
    /// <param name="lighting">The block to fill.</param>
    public void Prepare(List<ReflectionProbeComponent> probes, GpuImage array, Vector3 camera, int casters,
        bool settled, bool warm, ref LightingUbo lighting)
    {
        job = -1;
        Select(probes, camera);
        if (selected.Count == 0)
        {
            return;
        }

        if (cube is null)
        {
            var size = array.Extent.Width;
            cube = new ProbeCube(vulkan, filter, size, array);
            depth = new GpuImage(vulkan, new Extent2D(size, size), vulkan.Device.FindDepthFormat(),
                ImageUsageFlags.DepthStencilAttachmentBit);
        }

        var count = 0;
        foreach (var probe in selected)
        {
            var index = IndexOf(probe);
            ref var slot = ref slots[index];
            if (slot.Ready)
            {
                var min = probe.Min;
                lighting.Probes[count++] = new ReflectionProbeData
                {
                    Position = new Vector4(probe.Center, probe.Intensity),
                    BoxMin = new Vector4(min, probe.BlendDistance),
                    BoxMax = new Vector4(probe.Max, index + 1),
                };
            }

            if (settled && job < 0 && Stale(slot, probe, casters, warm))
            {
                (job, firstFace, lastFace) = (index, 0, CubeFaces.Count - 1);
                slot.SawLoad |= slot.Ready && slot.Casters != casters;
                (slot.Version, slot.Center, slot.Size) = (probe.CaptureVersion, probe.Center, probe.WorldSize);
                (slot.Casters, slot.SawWarm) = (casters, warm);
                realtimeFace = 0;
            }
        }

        lighting.Environment.Y = count;
        if (job < 0 && settled)
        {
            ScheduleRealtime();
        }
    }

    /// <summary>Renders the due faces and, after the last one, filters the probe; false when none was due.</summary>
    public bool Record(SceneFrame frame, float intensity)
    {
        if (job < 0 || slots[job].Probe is not { } probe)
        {
            return false;
        }

        var commandBuffer = frame.Info.CommandBuffer;
        for (var face = firstFace; face <= lastFace; face++)
        {
            ProbeCapture.Attach(commandBuffer, cube!.Image, depth!);
            ProbeCapture.Face(frame, vulkan.Vk, probe.Center, face, cube.Size, cube.Image.LayerView((uint)face),
                depth!.View, sky, intensity);
        }

        if (lastFace == CubeFaces.Count - 1)
        {
            cube!.Filter(commandBuffer, (uint)job + 1);
            slots[job].Ready = true;
        }

        return true;
    }

    /// <inheritdoc />
    public void Dispose() => Release();

    static bool Stale(in Slot slot, ReflectionProbeComponent probe, int casters, bool warm) =>
        !slot.Ready
        || slot.Version != probe.CaptureVersion
        || slot.Center != probe.Center
        || slot.Size != probe.WorldSize
        // Once more when the scene finished loading, and once when the indirect light has filled in.
        || (!slot.SawLoad && slot.Casters != casters)
        || (!slot.SawWarm && warm);

    // The nearest eight, in the order they blend; each keeps its cube slot while it stays among them.
    void Select(List<ReflectionProbeComponent> probes, Vector3 camera)
    {
        eye = camera;
        selected.Clear();
        selected.AddRange(probes);
        if (selected.Count > Probes)
        {
            selected.Sort(nearer);
            selected.RemoveRange(Probes, selected.Count - Probes);
        }

        BoxVolumeComponent.SortByPrecedence(selected);
        for (var i = 0; i < Probes; i++)
        {
            if (slots[i].Probe is { } held && !selected.Contains(held))
            {
                slots[i] = default;
            }
        }

        foreach (var probe in selected)
        {
            if (IndexOf(probe) < 0)
            {
                slots[IndexOf(null)] = new Slot { Probe = probe };
            }
        }
    }

    int IndexOf(ReflectionProbeComponent? probe)
    {
        for (var i = 0; i < Probes; i++)
        {
            if (ReferenceEquals(slots[i].Probe, probe))
            {
                return i;
            }
        }

        return -1;
    }

    void ScheduleRealtime()
    {
        for (var i = 0; i < Probes; i++)
        {
            var index = (realtimeSlot + i) % Probes;
            if (slots[index] is { Ready: true, Probe.UpdateMode: ProbeUpdateMode.Realtime })
            {
                if (index != realtimeSlot)
                {
                    (realtimeSlot, realtimeFace) = (index, 0);
                }

                (job, firstFace, lastFace) = (index, realtimeFace, realtimeFace);
                realtimeFace = (realtimeFace + 1) % CubeFaces.Count;
                if (realtimeFace == 0)
                {
                    realtimeSlot = (index + 1) % Probes;
                }

                return;
            }
        }
    }
}
