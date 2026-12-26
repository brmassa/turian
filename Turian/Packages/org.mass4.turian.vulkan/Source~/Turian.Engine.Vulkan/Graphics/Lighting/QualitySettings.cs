namespace Turian.Engine.Core;

/// <summary>The graphics settings one frame renders with, after the platform's limits.</summary>
readonly record struct QualitySettings(
    RenderQuality Shadows,
    RenderQuality AmbientOcclusion,
    RenderQuality Reflections,
    RenderQuality GlobalIllumination,
    Tonemapper Tonemapper,
    float Exposure,
    float ShadowDistance,
    bool TemporalAntialiasing,
    float Bloom)
{
    static readonly GraphicsSettings Defaults = new();

    /// <summary>Whether something reads how far surfaces moved since the previous frame.</summary>
    public bool ReadsMotion => TemporalAntialiasing || Reflections != RenderQuality.Off;

    // Phones throttle long before they run out of features, so every quality stops at Low there.
    static readonly RenderQuality Highest = OperatingSystem.IsAndroid() ? RenderQuality.Low : RenderQuality.High;

    /// <summary>Resolves the project's settings, or the defaults when there are none.</summary>
    public static QualitySettings From(GraphicsSettings? settings)
    {
        var source = settings ?? Defaults;
        return new QualitySettings(Cap(source.ShadowQuality), Cap(source.AmbientOcclusion),
            Cap(source.ScreenSpaceReflections), Cap(source.GlobalIllumination), source.Tonemapper, source.Exposure,
            source.ShadowDistance,
            // Tile-based GPUs get multisampling almost for free, and pay dearly for full-screen passes.
            source.TemporalAntialiasing && !OperatingSystem.IsAndroid(), Math.Clamp(source.Bloom, 0f, 1f));
    }

    static RenderQuality Cap(RenderQuality quality) => quality > Highest ? Highest : quality;
}
