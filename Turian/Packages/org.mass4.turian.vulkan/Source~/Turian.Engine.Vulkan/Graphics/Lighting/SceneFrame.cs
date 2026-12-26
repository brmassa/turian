namespace Turian.Engine.Core;

/// <summary>What the lighting passes read about the frame being rendered. One instance is reused.</summary>
sealed class SceneFrame
{
    /// <summary>The host's frame.</summary>
    public FrameInfo Info;

    /// <summary>The camera's view; its viewport covers the HDR target.</summary>
    public SceneView Camera;

    /// <summary>The camera's matrix the scene is drawn with, moved by less than a pixel for temporal antialiasing.</summary>
    public Matrix4x4 ViewProjection;

    /// <summary>The camera's matrix a frame ago, or this frame's without history.</summary>
    public Matrix4x4 PreviousViewProjection;

    /// <summary>How far <see cref="ViewProjection"/> moves the scene off its place, in clip space.</summary>
    public Vector2 Jitter;

    /// <summary>The settings this frame renders with.</summary>
    public QualitySettings Quality;

    /// <summary>The global UBO of the camera, with this frame's lights.</summary>
    public required GlobalUbo Ubo;

    /// <summary>Draws geometry into the passes' views.</summary>
    public required StandardRenderSystem Standard { get; init; }

    /// <summary>Set 3, which passes hand their images to.</summary>
    public required LightingSet Lighting { get; init; }

    /// <summary>The per-view copies of the global UBO.</summary>
    public required ViewUniforms Views { get; init; }

    /// <summary>The HDR target, with the previous frame's colour.</summary>
    public required HdrTarget Hdr { get; init; }

    /// <summary>The frame slot in flight.</summary>
    public int Slot => Info.FrameIndex;

    /// <summary>The active lights, in the order they take the UBO's slots.</summary>
    public IReadOnlyList<LightComponent> Lights => Standard.Lights;

    /// <summary>The queries the host times this frame with, or <c>null</c>.</summary>
    public GpuTimestampQueries? Timings;

    /// <summary>Ends a named phase of the frame's GPU timings; the work since the previous mark belongs to it.</summary>
    public void Mark(string phase) => Timings?.Mark(Info.CommandBuffer, phase);
}
