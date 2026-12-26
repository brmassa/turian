namespace Turian.Engine.Core;

/// <summary>
/// The irradiance volumes of a scene: the authored ones in precedence order, then a fine one that follows the camera
/// where no authored volume covers it, then a coarse one around it. The coarse one keeps its light across camera cuts,
/// so it stands in for probes the others have not captured yet. Each keeps an atlas layer until the set of authored
/// volumes changes.
/// </summary>
sealed class IrradianceVolumeSet
{
    /// <summary>The volumes a frame blends.</summary>
    public const int MaxVolumes = 4;

    static readonly Vector3Int AutomaticCounts = new(16, 8, 16);
    static readonly Vector3 AutomaticSpacing = new(2f);
    static readonly Vector3Int CoarseCounts = new(12, 4, 12);
    static readonly Vector3 CoarseSpacing = new(8f);

    readonly List<IrradianceVolumeComponent> authored = [];
    readonly Entry[] built = new Entry[MaxVolumes];
    readonly Volume[] active = new Volume[MaxVolumes];
    ProbeGrid? automatic;
    ProbeGrid? coarse;
    Node? root;
    int builtCount = -1;

    readonly record struct Entry(IrradianceVolumeComponent Component, Vector3 Min, Vector3 Max, float Spacing);

    /// <summary>A volume of this frame; its index among them is not its atlas layer.</summary>
    public readonly record struct Volume(ProbeGrid Grid, int Layer, float Blend, float Intensity);

    readonly ProbeGrid[] grids = new ProbeGrid[MaxVolumes];

    /// <summary>The volumes of this frame, highest priority first.</summary>
    public ReadOnlySpan<Volume> Active => active.AsSpan(0, Count);

    /// <summary>The number of volumes of this frame.</summary>
    public int Count { get; private set; }

    /// <summary>Atlas layers the volumes need.</summary>
    public int Layers { get; private set; }

    /// <summary>The most probes any volume holds.</summary>
    public int LargestGrid { get; private set; }

    /// <summary>Drops every grid, so the next <see cref="Update"/> starts again.</summary>
    public void Reset()
    {
        builtCount = -1;
        automatic = coarse = null;
        Array.Clear(built);
        Array.Clear(grids);
        authored.Clear();
        Count = 0;
    }

    /// <summary>
    /// Follows the scene. Returns true when the grids were rebuilt, so what the atlases hold belongs to nothing.
    /// </summary>
    public bool Update(Node sceneRoot, List<IrradianceVolumeComponent> volumes, Vector3 camera)
    {
        authored.Clear();
        authored.AddRange(volumes);
        BoxVolumeComponent.SortByPrecedence(authored);
        var count = Math.Min(authored.Count, MaxVolumes);
        var rebuilt = count != builtCount || !ReferenceEquals(root, sceneRoot);
        for (var i = 0; i < count && !rebuilt; i++)
        {
            rebuilt = built[i] != Describe(authored[i]);
        }

        if (rebuilt)
        {
            Rebuild(sceneRoot, count);
        }

        var covered = false;
        Count = 0;
        for (var i = 0; i < count; i++)
        {
            var component = authored[i];
            var (min, max) = (component.Min, component.Max);
            covered |= Vector3.Clamp(camera, min, max) == camera;
            active[Count++] = new Volume(grids[i], i, component.BlendDistance, component.Intensity);
        }

        if (!covered && automatic is not null)
        {
            active[Count++] = new Volume(automatic, count, AutomaticSpacing.X, 1f);
        }

        if (coarse is not null)
        {
            active[Count++] = new Volume(coarse, count + 1, CoarseSpacing.X, 1f);
        }

        return rebuilt;
    }

    static Entry Describe(IrradianceVolumeComponent component) =>
        new(component, component.Min, component.Max, component.Spacing);

    void Rebuild(Node sceneRoot, int count)
    {
        root = sceneRoot;
        builtCount = count;
        automatic = count < MaxVolumes ? ProbeGrid.Following(AutomaticCounts, AutomaticSpacing) : null;
        coarse = count + 1 < MaxVolumes ? ProbeGrid.Following(CoarseCounts, CoarseSpacing) : null;
        Layers = Math.Min(count + 2, MaxVolumes);
        LargestGrid = automatic?.Count ?? 1;
        for (var i = 0; i < count; i++)
        {
            var component = authored[i];
            built[i] = Describe(component);
            grids[i] = ProbeGrid.Fit(built[i].Min, built[i].Max, component.EffectiveSpacing);
            LargestGrid = Math.Max(LargestGrid, grids[i].Count);
        }
    }
}
