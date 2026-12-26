namespace Turian.Engine.Core;

/// <summary>Recording of the camera's draws and the state they bind.</summary>
public partial class StandardRenderSystem
{
    RecordState mainState;
    int firstBlended;
    int mainSlot;
    bool prepassed;

    // Whether a program's own shading stage decides which pixels exist, so no other stage may write its depth.
    readonly ConditionalWeakTable<SurfaceProgram, StrongBox<bool>> shapesDepth = [];

    /// <summary>
    /// Records the depth, normal and roughness of the camera's opaque and masked geometry, exactly the draws of
    /// <see cref="RecordOpaque"/> that follows, except those only their own shading can shape.
    /// </summary>
    internal void RecordPrepass(CommandBuffer commandBuffer, int frameSlot, DescriptorSet global)
    {
        var state = new RecordState { Pass = ScenePass.Prepass, CameraPrepass = true };
        BindFrameSets(commandBuffer, global, default);
        RecordCamera(commandBuffer, frameSlot, ref state);
        prepassed = true;
    }

    /// <summary>
    /// Records the camera's opaque and masked geometry inside the main pass, over the depth of
    /// <see cref="RecordPrepass"/> when it ran this frame.
    /// </summary>
    internal void RecordOpaque(CommandBuffer commandBuffer, int frameSlot, DescriptorSet global, DescriptorSet lighting)
    {
        mainState = new RecordState { Pass = ScenePass.Scene, AfterPrepass = prepassed };
        BindFrameSets(commandBuffer, global, lighting);
        RecordCamera(commandBuffer, frameSlot, ref mainState);
        prepassed = false;
    }

    void RecordCamera(CommandBuffer commandBuffer, int frameSlot, ref RecordState state)
    {
        mainSlot = frameSlot;
        var draws = CollectionsMarshal.AsSpan(renderList.Draws);
        firstBlended = 0;
        while (firstBlended < draws.Length && !draws[firstBlended].Blended)
        {
            firstBlended++;
        }

        if (!draws.IsEmpty)
        {
            // One instance per draw, at the draw's index: merged runs read consecutive instances, and an indirect
            // command's first instance is its candidate index. The prepass has written them for the main pass.
            var instances = FrameInstances(frameInstances, mainSlot, draws.Length);
            if (!prepassed)
            {
                WriteInstances(instances.Instances, draws);
            }

            BindInstances(commandBuffer, instances.Set);
            RecordDrawItems(commandBuffer, ref state, draws, 0, firstBlended);
        }

        foreach (var batch in batches.Visible)
        {
            RecordBatch(commandBuffer, batch, ref state, blended: false);
        }
    }

    // In a main pass over a prepass, a draw the prepass holds only has to equal its depth; the others still write theirs.
    void SelectPass(ref RecordState state, MaterialResource material)
    {
        if (state.AfterPrepass)
        {
            state.Pass = !material.Blended && InPrepass(material) ? ScenePass.SceneAfterPrepass : ScenePass.Scene;
        }
    }

    bool InPrepass(MaterialResource material)
    {
        if (material.SurfaceProgram is not { Depth: null } program)
        {
            return true;
        }

        if (!shapesDepth.TryGetValue(program, out var shapes))
        {
            shapes = new StrongBox<bool>(ShapesDepth(program.Fragment));
            shapesDepth.Add(program, shapes);
        }

        return !material.Masked && !shapes.Value;
    }

    // Looks for a discard or a written depth in the SPIR-V: instructions start after the five header words.
    static bool ShapesDepth(byte[] spirv)
    {
        const int kill = 252, terminate = 4416, demote = 5380, executionMode = 16, depthReplacing = 12;
        var words = MemoryMarshal.Cast<byte, uint>(spirv);
        for (var i = 5; i < words.Length;)
        {
            var opcode = (int)(words[i] & 0xFFFF);
            var length = (int)(words[i] >> 16);
            if (opcode is kill or terminate or demote
                || (opcode == executionMode && length > 2 && words[i + 2] == depthReplacing))
            {
                return true;
            }

            if (length == 0)
            {
                break;
            }

            i += length;
        }

        return false;
    }

    /// <summary>Records the camera's blended geometry, after <see cref="RecordOpaque"/> in the same pass.</summary>
    internal void RecordBlended(CommandBuffer commandBuffer)
    {
        var draws = CollectionsMarshal.AsSpan(renderList.Draws);
        if (firstBlended < draws.Length)
        {
            BindInstances(commandBuffer, frameInstances[mainSlot % frameInstances.Length]!.Set);
            RecordDrawItems(commandBuffer, ref mainState, draws, firstBlended, draws.Length);
        }

        foreach (var batch in batches.Visible)
        {
            RecordBatch(commandBuffer, batch, ref mainState, blended: true);
        }
        FrameStats = CollectStatistics ? new RenderFrameStats
        {
            DrawCalls = mainState.Draws,
            Instances = mainState.Instances,
            Triangles = mainState.Triangles,
            MaterialBinds = mainState.MaterialBinds,
            PipelineBinds = mainState.PipelineBinds,
            Submeshes = CullingStats,
            Indirect = indirect,
        } : default;

        // Every material a visible scene needs has resolved by the end of the first frame, so this
        // reports the settled total once rather than counting textures as they stream in.
        TextureMemoryReport.ReportIfChanged(vulkan.Device);
    }

    unsafe void BindFrameSets(CommandBuffer commandBuffer, DescriptorSet global, DescriptorSet lighting)
    {
        vulkan.Vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, pipelineLayout, 0, 1, in global, 0,
            null);
        // Depth-only and prepass views have no lighting to read.
        if (lighting.Handle != 0)
        {
            vulkan.Vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, pipelineLayout, 3, 1,
                in lighting, 0, null);
        }
    }

    void RecordDrawItems(CommandBuffer commandBuffer, ref RecordState state, ReadOnlySpan<DrawItem> draws, int from,
        int to)
    {
        for (var start = from; start < to;)
        {
            ref readonly var draw = ref draws[start];
            var count = indirect ? 1 : RenderList.RunLength(draws[..to], start);
            if (state.CameraPrepass && !InPrepass(draw.Material))
            {
                start += count;
                continue;
            }

            SelectPass(ref state, draw.Material);
            Bind(commandBuffer, ref state, draw.Model, draw.Material);
            if (indirect)
            {
                draw.Model.DrawSubMeshIndirect(commandBuffer, occlusion!.IndirectBuffer, (ulong)start * 20);
            }
            else
            {
                draw.Model.DrawSubMesh(commandBuffer, draw.SubMesh, (uint)count, (uint)start);
            }

            state.Count(draw.Model, draw.SubMesh, count);
            start += count;
        }
    }

    void RecordBatch(CommandBuffer commandBuffer, InstanceBatch batch, ref RecordState state, bool blended)
    {
        // A batch whose upload was never recorded has nothing valid to draw yet.
        if (batch.Buffer is not { } buffer || batch.Count == 0)
        {
            return;
        }

        var model = batch.Model;
        for (var i = 0; i < model.SubMeshes.Count; i++)
        {
            var material = ResolveMaterial(batch.Component.ModelAssetId, model.SubMeshes[i].MaterialIndex,
                batch.Component.Material);
            if (material.Blended != blended || (state.CameraPrepass && !InPrepass(material)))
            {
                continue;
            }

            BindInstances(commandBuffer, buffer.Set);
            SelectPass(ref state, material);
            Bind(commandBuffer, ref state, model, material);
            model.DrawSubMesh(commandBuffer, i, (uint)batch.Count, 0);
            state.Count(model, i, batch.Count);
        }
    }

    /// <summary>The state bound while recording one pass, and the counts it reports.</summary>
    struct RecordState
    {
        public ScenePass Pass;
        public bool CameraPrepass;
        public bool AfterPrepass;
        public VulkanModel? Model;
        public MaterialResource? Material;
        public StandardPipeline? Pipeline;
        public int Draws;
        public int Instances;
        public long Triangles;
        public int MaterialBinds;
        public int PipelineBinds;

        /// <summary>Counts one draw command of <paramref name="instances"/> instances of a submesh.</summary>
        public void Count(VulkanModel model, int subMesh, int instances)
        {
            Draws++;
            Instances += instances;
            Triangles += model.SubMeshes[subMesh].IndexCount / 3 * instances;
        }
    }
}
