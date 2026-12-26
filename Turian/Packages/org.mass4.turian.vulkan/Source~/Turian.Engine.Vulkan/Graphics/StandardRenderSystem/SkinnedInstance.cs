namespace Turian.Engine.Core;

/// <summary>
/// One <see cref="SkinnedModelComponent"/>'s GPU resources: the posed vertices, drawn through <see cref="Model"/>, and
/// the joint matrices, morph weights and descriptors of each frame in flight.
/// </summary>
sealed class SkinnedInstance : IDisposable
{
    const float smallestWeight = 1e-6f;

    // Per frame: four vectors a joint matrix, then one an active morph target.
    readonly Buffer[] inputs = new Buffer[SwapChain.MaxFramesInFlight];
    readonly DescriptorSet[] sets = new DescriptorSet[SwapChain.MaxFramesInFlight];
    readonly DescriptorPool pool;
    readonly Vulkan vulkan;
    readonly Buffer posed;
    Buffer? previous;
    Vector4[] pose;
    Vector4[] next;
    long poseFrame = -1;

    /// <summary>Allocates the buffers, starting the posed vertices as the bind pose.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="layout">The layout of the four storage buffers the skinning shader binds.</param>
    /// <param name="component">The component posed.</param>
    /// <param name="source">Its model, which must have a deform buffer.</param>
    /// <param name="morphs">The morph targets of the mesh drawn, or null.</param>
    public SkinnedInstance(Vulkan vulkan, DescriptorSetLayout layout, SkinnedModelComponent component,
        VulkanModel source, MeshMorphs? morphs)
    {
        this.vulkan = vulkan;
        Component = component;
        Source = source;
        Morphs = morphs;
        JointCount = source.IsSkinned ? component.JointCount : 0;
        var elements = (uint)Math.Max(1, (JointCount * 4) + (morphs?.Targets.Count ?? 0));
        pose = new Vector4[elements];
        next = new Vector4[elements];
        posed = new Buffer(vulkan, Vertex.SizeOf(), source.VertexCount,
            BufferUsageFlags.VertexBufferBit | BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit
            | BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.DeviceLocalBit);
        // A frame that draws without dispatching then shows the bind pose instead of uninitialized memory.
        vulkan.Device.CopyBuffer(source.VertexBuffer.VkBuffer, posed.VkBuffer, posed.BufferSize);
        Model = new VulkanModel(source, posed);

        var frames = (uint)inputs.Length;
        pool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device).SetMaxSets(frames)
            .AddPoolSize(DescriptorType.StorageBuffer, frames * 4).Build();
        for (var i = 0; i < inputs.Length; i++)
        {
            inputs[i] = new Buffer(vulkan, (ulong)Unsafe.SizeOf<Vector4>(), elements,
                BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            if (inputs[i].Map() != Result.Success
                || !new DescriptorSetWriter(vulkan.Vk, vulkan.Device, layout)
                    .WriteBuffer(0, source.VertexBuffer.DescriptorInfo())
                    .WriteBuffer(1, source.DeformBuffer!.DescriptorInfo())
                    .WriteBuffer(2, posed.DescriptorInfo())
                    .WriteBuffer(3, inputs[i].DescriptorInfo())
                    .Build(pool, layout.GetDescriptorSetLayout(), ref sets[i]))
            {
                throw new VulkanException("Skinning buffer setup failed.");
            }
        }
    }

    /// <summary>The component posed.</summary>
    public SkinnedModelComponent Component { get; }

    /// <summary>The model whose bind-pose vertices are posed.</summary>
    public VulkanModel Source { get; }

    /// <summary>The source model viewed through the posed vertices.</summary>
    public VulkanModel Model { get; }

    /// <summary>The morph targets of the mesh drawn, or null.</summary>
    public MeshMorphs? Morphs { get; }

    /// <summary>The number of joint matrices the buffers hold.</summary>
    public int JointCount { get; }

    /// <summary>The number of targets with a weight in the latest pose read.</summary>
    public uint ActiveTargets { get; private set; }

    /// <summary>The first vertex to pose.</summary>
    public uint First { get; private set; }

    /// <summary>One past the last vertex to pose.</summary>
    public uint End { get; private set; }

    /// <summary>Goes up each time <see cref="ReadPose"/> finds a pose unlike the last one; zero before the first.</summary>
    public int PoseVersion { get; private set; }

    /// <summary>The frame the vertices were last posed in, and the <see cref="PoseVersion"/> they show.</summary>
    public (long Frame, int Version) Posed { get; set; } = (-1, 0);

    /// <summary>The box around the posed mesh, empty when the skin records no bounds.</summary>
    public Bounds WorldBounds { get; set; }

    /// <summary>The frame the component was last gathered in.</summary>
    public long LastSeen { get; set; }

    /// <summary>
    /// Copies the posed vertices before they are posed anew, when they show the previous frame and the pose changed;
    /// otherwise the model has no <see cref="VulkanModel.PreviousVertices"/>.
    /// </summary>
    /// <param name="commandBuffer">A command buffer ordered after the last use of the vertices.</param>
    public void KeepPrevious(CommandBuffer commandBuffer)
    {
        ReadPose();
        Model.PreviousVertices = null;
        if (Posed.Frame != LastSeen - 1 || Posed.Version == PoseVersion || End == First)
        {
            return;
        }

        Model.PreviousVertices = previous ??= new Buffer(vulkan, Vertex.SizeOf(), Source.VertexCount,
            BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        var start = (ulong)First * Vertex.SizeOf();
        BufferCopy region = new(start, start, (ulong)(End - First) * Vertex.SizeOf());
        vulkan.Vk.CmdCopyBuffer(commandBuffer, posed.VkBuffer, previous.VkBuffer, 1, in region);
    }

    /// <summary>Limits posing to the vertices the submeshes from <paramref name="start"/> to <paramref name="end"/> read.</summary>
    /// <param name="start">The first submesh drawn.</param>
    /// <param name="end">One past the last submesh drawn.</param>
    public void SelectSubMeshes(int start, int end)
    {
        (First, End) = (uint.MaxValue, 0);
        for (var i = start; i < end; i++)
        {
            var (first, last) = Source.VertexRanges[i];
            First = Math.Min(First, first);
            End = Math.Max(End, last);
        }

        First = Math.Min(First, End);
    }

    /// <summary>Gets how far the current weights may move any vertex from its bind place.</summary>
    /// <param name="component">The component posed.</param>
    /// <param name="morphs">The morph targets of the mesh drawn.</param>
    public static float MorphRadius(SkinnedModelComponent component, MeshMorphs morphs)
    {
        var radius = 0f;
        for (var i = 0; i < morphs.Targets.Count; i++)
        {
            radius += Math.Abs(component.AppliedMorphWeight(i)) * morphs.Targets[i].Radius;
        }

        return radius;
    }

    /// <summary>
    /// Reads the component's joint matrices and morph weights, once a frame, and raises <see cref="PoseVersion"/> when
    /// they differ from the last ones read.
    /// </summary>
    public void ReadPose()
    {
        if (poseFrame == LastSeen)
        {
            return;
        }

        poseFrame = LastSeen;
        Component.WriteJointMatrices(MemoryMarshal.Cast<Vector4, Matrix4x4>(next.AsSpan(0, JointCount * 4)));
        ActiveTargets = 0;
        for (var i = 0; i < (Morphs?.Targets.Count ?? 0); i++)
        {
            var target = Morphs!.Targets[i];
            var weight = Component.AppliedMorphWeight(i);
            if (Math.Abs(weight) > smallestWeight && target.VertexCount > 0)
            {
                // The shader reads these as integers, so the bits are kept, not the values.
                next[(JointCount * 4) + (int)ActiveTargets++] = new Vector4(weight,
                    BitConverter.UInt32BitsToSingle(target.FirstVertex),
                    BitConverter.UInt32BitsToSingle(target.VertexCount),
                    BitConverter.UInt32BitsToSingle(target.DeltaStart));
            }
        }

        next.AsSpan((JointCount * 4) + (int)ActiveTargets).Clear();
        if (PoseVersion == 0
            || !MemoryMarshal.AsBytes(next.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(pose.AsSpan())))
        {
            PoseVersion++;
            (pose, next) = (next, pose);
        }
    }

    /// <summary>Writes the component's current pose for one frame and returns that frame's descriptors.</summary>
    /// <param name="frame">The frame slot, which no submitted work may still read.</param>
    public DescriptorSet Upload(int frame)
    {
        ReadPose();
        var slot = frame % inputs.Length;
        pose.CopyTo(inputs[slot].AsSpan<Vector4>());
        return sets[slot];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pool.Dispose();
        foreach (var buffer in inputs)
        {
            buffer.Dispose();
        }

        previous?.Dispose();
        Model.Dispose();
    }
}
