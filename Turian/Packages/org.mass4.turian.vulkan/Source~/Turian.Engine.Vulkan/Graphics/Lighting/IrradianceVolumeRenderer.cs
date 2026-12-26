namespace Turian.Engine.Core;

/// <summary>Schedules the irradiance volumes' probes within a budget, captures and blends them.</summary>
sealed class IrradianceVolumeRenderer : IDisposable
{
    // Captures are deterministic, so a low hysteresis costs no noise and follows changes within a few refreshes.
    const float Hysteresis = 0.6f;

    // Full refreshes after the last change: each carries the light one bounce further.
    const int SettleCycles = 4;

    // A settled volume still refreshes a probe every so many frames, for changes nothing here sees, such as a material's.
    const int SettledInterval = 4;

    // The probes ahead of the camera come first: this many cells away from it.
    const float FocusCells = 3f;

    readonly Vulkan vulkan;
    readonly EnvironmentSky sky;
    readonly LightingSet lightingSet;
    readonly IrradianceVolumeSet volumes = new();
    readonly IrradianceAtlas atlas;
    readonly ProbeRequest[] requests = new ProbeRequest[IrradianceAtlas.Captures];
    readonly int[] invalidated = new int[ProbeGrid.MaxProbes];
    int captured;
    int updates;
    int turn;
    int owed;
    int probes;
    int lightSignature;

    public IrradianceVolumeRenderer(Vulkan vulkan, LightingSet lightingSet, EnvironmentSky sky, int slots)
    {
        this.vulkan = vulkan;
        this.lightingSet = lightingSet;
        this.sky = sky;
        atlas = new IrradianceAtlas(vulkan, slots);
    }

    /// <summary>Every probe of this frame's volumes has been captured.</summary>
    public bool Warm { get; private set; } = true;

    /// <summary>Drops the volumes and their images.</summary>
    public void Release()
    {
        captured = updates = 0;
        Warm = true;
        if (atlas.Irradiance is null)
        {
            return;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        atlas.Release();
        volumes.Reset();
        lightingSet.Set(LightingBinding.ProbeIrradiance, default);
        lightingSet.Set(LightingBinding.ProbeDistance, default);
        lightingSet.Invalidate();
    }

    /// <summary>Picks this frame's probes and describes the volumes in the lighting block.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="environmentVersion">Changes with the environment's look.</param>
    /// <param name="lighting">The block to fill.</param>
    public void Prepare(SceneFrame frame, int environmentVersion, ref LightingUbo lighting)
    {
        var camera = frame.Camera.Position;
        var rebuilt = volumes.Update(frame.Info.Root, frame.Standard.IrradianceVolumes, camera);
        if (atlas.Ensure(volumes.Layers, volumes.LargestGrid, rebuilt))
        {
            lightingSet.Set(LightingBinding.ProbeIrradiance, atlas.Irradiance!.View);
            lightingSet.Set(LightingBinding.ProbeDistance, atlas.Distance!.View);
            lightingSet.Invalidate();
        }

        var active = volumes.Active;
        var entries = atlas.Updates(frame.Slot);
        TrackChanges(frame, active, HashCode.Combine(environmentVersion, lighting.Environment.X));
        Schedule(active, frame.Camera, frame.Quality.GlobalIllumination, entries);
        updates = captured;
        Warm = true;
        for (var i = 0; i < active.Length; i++)
        {
            var (grid, layer, blend, intensity) = active[i];
            var stale = grid.TakeInvalidated(invalidated);
            for (var s = 0; s < stale; s++)
            {
                entries[updates++] = new IrradianceAtlas.Update((uint)invalidated[s], (uint)layer, 0, -1f);
            }

            var fading = grid.TakeFading(invalidated);
            for (var s = 0; s < fading; s++)
            {
                entries[updates++] = new IrradianceAtlas.Update((uint)invalidated[s], (uint)layer, 0, -2f);
            }

            Warm &= grid.Unfilled == 0;
            var counts = grid.Counts;
            var baseCell = grid.BaseCell;
            lighting.Volumes[i] = new IrradianceVolumeData
            {
                Origin = new Vector4(grid.Origin, blend),
                Spacing = new Vector4(grid.Spacing, intensity),
                Counts = new Int4(counts.X, counts.Y, counts.Z, layer),
                BaseCell = new Int4(baseCell.X, baseCell.Y, baseCell.Z, 0),
            };
        }

        lighting.Environment.Z = active.Length;
    }

    /// <summary>Draws the scheduled probes and blends them; true when there were any.</summary>
    public bool Record(SceneFrame frame, float intensity)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        atlas.Initialise(commandBuffer);
        if (updates == 0)
        {
            return false;
        }

        if (captured > 0)
        {
            var (color, depth) = (atlas.Color!, atlas.Depth!);
            ProbeCapture.Attach(commandBuffer, color, depth);
            for (var i = 0; i < captured; i++)
            {
                for (var face = 0; face < CubeFaces.Count; face++)
                {
                    var layer = (uint)(i * CubeFaces.Count + face);
                    ProbeCapture.Face(frame, vulkan.Vk, requests[i].Position, face, IrradianceAtlas.FaceSize,
                        color.LayerView(layer), depth.LayerView(layer), sky, intensity);
                }
            }
        }

        atlas.Blend(commandBuffer, frame.Slot, (uint)updates);
        return true;
    }

    /// <inheritdoc />
    public void Dispose() => atlas.Dispose();

    // Light that reaches the probes changed: they owe a few refreshes, after which the captures can rest.
    void TrackChanges(SceneFrame frame, ReadOnlySpan<IrradianceVolumeSet.Volume> active, int environment)
    {
        var signature = new HashCode();
        signature.Add(environment);
        for (var i = 0; i < frame.Lights.Count; i++)
        {
            var light = frame.Lights[i];
            if (light.Node is { } node)
            {
                var transform = node.GlobalTransform;
                signature.Add(transform.Position);
                signature.Add(transform.Forward);
                signature.Add(HashCode.Combine(light.Type, light.Intensity, light.Color, light.CastShadows,
                    light.CullingMask));
            }
        }

        var hash = signature.ToHashCode();
        var changed = hash != lightSignature || frame.Standard.GeometryChanged;
        lightSignature = hash;
        probes = 0;
        foreach (var volume in active)
        {
            probes += volume.Grid.Count;
            changed |= volume.Grid.Unfilled > 0;
        }

        owed = changed ? probes * SettleCycles : Math.Min(owed, probes * SettleCycles);
    }

    int Budget(ReadOnlySpan<IrradianceVolumeSet.Volume> active, RenderQuality quality)
    {
        if (Empty(active[^1].Grid))
        {
            return IrradianceAtlas.Captures;
        }

        if (owed <= 0)
        {
            return turn % SettledInterval == 0 ? 1 : 0;
        }

        var (refresh, fill) = quality switch
        {
            RenderQuality.Low => (1, 1),
            RenderQuality.Medium => (1, 2),
            _ => (2, 4),
        };
        // The first refresh after a change shows it, the later ones only add bounces.
        return Filling(active) || owed > probes * (SettleCycles - 1) ? fill : refresh;
    }

    // Nothing stands in for the last volume, so it fills at full speed until only its far probes are left.
    static bool Empty(ProbeGrid grid) => grid.Unfilled * 4 > grid.Count;

    static bool Filling(ReadOnlySpan<IrradianceVolumeSet.Volume> active)
    {
        foreach (var volume in active)
        {
            if (volume.Grid.Unfilled > 0)
            {
                return true;
            }
        }

        return false;
    }

    // Volumes share the budget in turns. While one fills, the filled ones only refresh now and then.
    void Schedule(ReadOnlySpan<IrradianceVolumeSet.Volume> active, in SceneView camera, RenderQuality quality,
        Span<IrradianceAtlas.Update> entries)
    {
        captured = 0;
        if (active.IsEmpty)
        {
            return;
        }

        turn = (turn + 1) & 0xFFFF;
        var budget = Budget(active, quality);
        var fillOnly = turn % 4 != 0 && Filling(active);
        var lastEmpty = Empty(active[^1].Grid);
        for (var k = 0; k < active.Length; k++)
        {
            var index = (turn + k) % active.Length;
            var (grid, layer, _, _) = active[index];
            var waits = lastEmpty ? index != active.Length - 1 : fillOnly && grid.Unfilled == 0;
            var share = waits ? 0 : (budget - captured + active.Length - k - 1) / (active.Length - k);
            if (fillOnly && !waits)
            {
                share = budget - captured;
            }

            var focus = camera.Position + camera.Front * (FocusCells * grid.Spacing.X);
            // Also without a share, so a following volume keeps up with the camera.
            var count = grid.NextProbes(requests.AsSpan(captured, share), camera.Position, focus);
            var reach = 1.5f * grid.Spacing.Length();
            for (var i = captured; i < captured + count; i++)
            {
                entries[i] = new IrradianceAtlas.Update((uint)requests[i].Index, (uint)layer, (uint)i,
                    requests[i].Fresh ? 0f : Hysteresis, reach);
            }

            captured += count;
        }

        owed -= captured;
    }
}
