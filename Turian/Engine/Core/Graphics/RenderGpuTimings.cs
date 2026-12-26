namespace Turian.Engine.Core;

/// <summary>
/// GPU milliseconds of the lighting techniques and the main pass in one frame; a phase that did not run is zero.
/// </summary>
/// <param name="ShadowMilliseconds">Rendering the shadow maps.</param>
/// <param name="ProbeMilliseconds">Capturing and filtering probes.</param>
/// <param name="AmbientOcclusionMilliseconds">Computing ambient occlusion.</param>
/// <param name="ReflectionMilliseconds">Computing screen-space reflections.</param>
/// <param name="MainMilliseconds">Drawing the scene: its depth and motion, when those go first, and its shading.</param>
/// <param name="PostMilliseconds">Temporal antialiasing and bloom.</param>
public readonly record struct RenderGpuTimings(double ShadowMilliseconds, double ProbeMilliseconds,
    double AmbientOcclusionMilliseconds, double ReflectionMilliseconds, double MainMilliseconds,
    double PostMilliseconds)
{
    /// <summary>Picks the reported phases, by name, out of a frame's timings.</summary>
    internal static RenderGpuTimings From(ReadOnlySpan<GpuPassTiming> passes)
    {
        var timings = default(RenderGpuTimings);
        foreach (var pass in passes)
        {
            var milliseconds = pass.DurationMilliseconds;
            timings = pass.Name switch
            {
                "Shadow maps" => timings with { ShadowMilliseconds = milliseconds },
                "Probe captures" => timings with { ProbeMilliseconds = milliseconds },
                "Ambient occlusion" => timings with { AmbientOcclusionMilliseconds = milliseconds },
                "Reflections" => timings with { ReflectionMilliseconds = milliseconds },
                "Geometry prepass" or "Object motion" or "Main pass" => timings with
                {
                    MainMilliseconds = timings.MainMilliseconds + milliseconds,
                },
                "Temporal antialiasing" or "Bloom" => timings with
                {
                    PostMilliseconds = timings.PostMilliseconds + milliseconds,
                },
                _ => timings,
            };
        }

        return timings;
    }
}
