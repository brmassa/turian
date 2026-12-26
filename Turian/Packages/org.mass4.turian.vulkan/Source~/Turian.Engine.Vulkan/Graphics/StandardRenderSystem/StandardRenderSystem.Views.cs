namespace Turian.Engine.Core;

/// <summary>
/// Drawing from views other than the camera's culled list: shadow maps, probe captures and the prepass. Their casters
/// are every opaque and masked submesh of the scene, built by the first view of a frame.
/// </summary>
public partial class StandardRenderSystem
{
    readonly List<DrawItem> casters = [];
    readonly InstanceBuffer?[] casterInstances = new InstanceBuffer?[SwapChain.MaxFramesInFlight];
    InstanceBuffer? casterFrame;
    Matrix4x4 cameraView;

    /// <summary>The casters built for this frame; empty unless a view was recorded.</summary>
    internal int CasterCount => casters.Count;

    /// <summary>
    /// Records every caster and instanced batch that <paramref name="view"/> sees, inside a pass with the
    /// attachments of <paramref name="pass"/>. Call it after <see cref="Prepare"/> and <see cref="UploadBatches"/>.
    /// </summary>
    internal void RecordView(CommandBuffer commandBuffer, int frameSlot, in SceneView view, ScenePass pass,
        DescriptorSet global, DescriptorSet lighting)
    {
        BuildCasters(frameSlot);
        DynamicRendering.SetViewport(vulkan.Vk, commandBuffer, view.Viewport);
        BindFrameSets(commandBuffer, global, lighting);
        var state = new RecordState { Pass = pass };
        var draws = CollectionsMarshal.AsSpan(casters);
        if (casterFrame is { } instances && !draws.IsEmpty)
        {
            BindInstances(commandBuffer, instances.Set);
            for (var start = 0; start < draws.Length;)
            {
                ref readonly var draw = ref draws[start];
                if (!Visible(draw, view, pass))
                {
                    start++;
                    continue;
                }

                var end = start + 1;
                while (end < draws.Length && SameDraw(draws[end], draw) && Visible(draws[end], view, pass))
                {
                    end++;
                }

                Bind(commandBuffer, ref state, draw.Model, draw.Material);
                draw.Model.DrawSubMesh(commandBuffer, draw.SubMesh, (uint)(end - start), (uint)start);
                start = end;
            }
        }

        foreach (var batch in batches.Gathered)
        {
            if ((pass != ScenePass.Shadow || batch.Component.CastShadows)
                && GeometryUtility.TestPlanesAabb(view.Planes, batch.Component.WorldBounds))
            {
                RecordBatch(commandBuffer, batch, ref state, blended: false);
            }
        }
    }

    static bool Visible(in DrawItem draw, in SceneView view, ScenePass pass) =>
        (pass != ScenePass.Shadow || draw.CastShadows)
        && view.Sees(draw.WorldBounds);

    static bool SameDraw(in DrawItem a, in DrawItem b) =>
        ReferenceEquals(a.Model, b.Model) && a.SubMesh == b.SubMesh && ReferenceEquals(a.Material, b.Material);

    void BuildCasters(int frameSlot)
    {
        if (casterFrame is not null || renderList.Models.Count == 0)
        {
            return;
        }

        AddModels(casters, cameraView, cull: false);
        RenderList.Sort(casters);
        var draws = CollectionsMarshal.AsSpan(casters);
        casterFrame = FrameInstances(casterInstances, frameSlot, Math.Max(1, draws.Length));
        WriteInstances(casterFrame.Instances, draws);
    }
}
