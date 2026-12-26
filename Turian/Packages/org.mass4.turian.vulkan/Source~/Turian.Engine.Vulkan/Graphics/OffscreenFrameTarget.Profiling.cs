namespace Turian.Engine.Core;

public partial class OffscreenFrameTarget
{
    /// <summary>The queries phases are marked on this frame, or <c>null</c> when nothing is timed.</summary>
    internal GpuTimestampQueries? ActiveTimings { get; private set; }

    /// <summary>The lighting phases of the last measured frame, or <c>null</c> without GPU timestamps.</summary>
    internal RenderGpuTimings? GpuTimings { get; private set; }

#if !TURIAN_NO_CPU_MARKERS
    Profiler.GpuCapture gpuCapture;
    GpuTimestampQueries? gpuQueries;
    long gpuSubmitStart;

    /// <summary>Every phase of the last timed frame, in submission order.</summary>
    internal ReadOnlySpan<GpuPassTiming> GpuPasses => gpuQueries is null ? [] : gpuQueries.Passes;

    void BeginGpuCapture(bool captureGpu, bool measureGpu)
    {
        GpuTimings = null;
        ActiveTimings = null;
        gpuCapture = captureGpu ? Profiler.BeginGpuSubmission() : default;
        if (!gpuCapture.IsActive && !measureGpu)
        {
            return;
        }
        ActiveTimings = gpuQueries ??= new GpuTimestampQueries(vk, device);
        gpuQueries.Begin(commandBuffer);
    }

    void CompleteGpuCapture()
    {
        if (ActiveTimings is not { } queries)
        {
            return;
        }
        ActiveTimings = null;
        var status = queries.Read(Stopwatch.GetElapsedTime(gpuSubmitStart));
        if (status == GpuSubmissionStatus.Complete)
        {
            GpuTimings = RenderGpuTimings.From(queries.Passes);
        }
        if (gpuCapture.IsActive)
        {
            // The profiler keeps the timings past this frame, so it gets its own copy.
            gpuCapture.Complete(status, queries.Passes.ToArray(), CaptureGraphicsMemory());
            gpuCapture = default;
        }
    }
#endif
}
