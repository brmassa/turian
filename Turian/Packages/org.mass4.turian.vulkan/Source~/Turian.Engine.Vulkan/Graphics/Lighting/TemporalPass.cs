namespace Turian.Engine.Core;

/// <summary>Averages the jittered frames of the scene into the antialiased image that is shown.</summary>
sealed class TemporalPass(Vulkan vulkan, Buffer[] uniforms, Sampler sampler) : IDisposable
{
    const int JitterPhases = 8;
    const float HistoryWeight = 0.9f;

    readonly ScreenSpaceStage stage = new(vulkan, "temporal.comp.spv", uniforms, 16, DescriptorType.SampledImage,
        DescriptorType.SampledImage, DescriptorType.SampledImage, DescriptorType.Sampler,
        DescriptorType.StorageImage, DescriptorType.SampledImage);
    int averaged;

    /// <summary>Where inside its pixels this frame samples the scene, in pixels from their middle.</summary>
    public Vector2 Jitter { get; private set; }

    /// <summary>Moves on to the next sample position, or starts over when there is no history to add it to.</summary>
    public void Advance(bool hasHistory)
    {
        // Counts on in whole rounds of the jitter, so it never overflows.
        averaged = !hasHistory ? 0 : averaged < 2 * JitterPhases ? averaged + 1 : JitterPhases + 1;
        var phase = averaged % JitterPhases;
        Jitter = phase == 0 ? Vector2.Zero : new Vector2(Halton(phase, 2) - 0.5f, Halton(phase, 3) - 0.5f);
    }

    /// <summary>Resolves the scene, which is in its attachment layout, into the target's current image.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="depth">Its depth, with one sample.</param>
    /// <param name="motion">How far its surfaces moved.</param>
    /// <param name="showsMotion">Whether to draw the motion instead of the scene.</param>
    public void Record(SceneFrame frame, GpuImage depth, GpuImage motion, bool showsMotion)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        var hdr = frame.Hdr;
        hdr.Scene.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal, PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderSampledReadBit);
        hdr.Current.Transition(commandBuffer, ImageLayout.General, PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderStorageWriteBit);
        stage.Write(frame.Slot,
        [
            Sampled(hdr.Scene), Sampled(depth), Sampled(hdr.Previous), new DescriptorImageInfo { Sampler = sampler },
            new DescriptorImageInfo { ImageLayout = ImageLayout.General, ImageView = hdr.Current.View },
            Sampled(motion),
        ]);
        // The first frames count evenly, so a new view is smooth after a few of them.
        var keep = Math.Min(HistoryWeight, averaged / (averaged + 1f));
        stage.Push(commandBuffer, new TemporalPush(Jitter, keep, showsMotion ? 1f : 0f));
        stage.Dispatch(commandBuffer, frame.Slot, hdr.Extent);
    }

    /// <inheritdoc />
    public void Dispose() => stage.Dispose();

    static DescriptorImageInfo Sampled(GpuImage image) =>
        new() { ImageLayout = ImageLayout.ShaderReadOnlyOptimal, ImageView = image.View };

    static float Halton(int index, int radix)
    {
        var (result, fraction) = (0f, 1f);
        for (; index > 0; index /= radix)
        {
            fraction /= radix;
            result += fraction * (index % radix);
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct TemporalPush(Vector2 Jitter, float Keep, float ShowsMotion);
}
