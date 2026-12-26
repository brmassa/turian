namespace Turian.Engine.Core;

/// <summary>
/// What a screen-space effect costs at one quality level. Ambient occlusion and reflections have their own settings,
/// so each pass looks its level up separately; <c>Off</c> skips the pass and never gets here.
/// </summary>
/// <param name="Scale">Trace resolution. Half costs a quarter; the depth-aware filters restore the edges.</param>
/// <param name="Slices">GTAO directions per pixel. The 4x4 denoise turns n slices into 16n distinct angles.</param>
/// <param name="Steps">GTAO samples per side of a slice, spaced quadratically to favour contact shadows.</param>
/// <param name="Radius">GTAO reach in metres: furniture-sized occlusion, which probes are too coarse to hold.</param>
/// <param name="SsrSteps">March samples per ray; longer strides are recovered by the binary refinement.</param>
readonly record struct ScreenSpaceQuality(float Scale, int Slices, int Steps, float Radius, int SsrSteps)
{
    /// <summary>The counts for one level; anything below Medium, including a capped platform, gets the cheapest.</summary>
    public static ScreenSpaceQuality For(RenderQuality quality) => quality switch
    {
        RenderQuality.High => new(1f, 3, 8, 1.5f, 96),
        RenderQuality.Medium => new(0.5f, 3, 6, 1.5f, 64),
        _ => new(0.5f, 2, 4, 1f, 32),
    };
}
