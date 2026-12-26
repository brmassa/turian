namespace Turian.Engine.Core;

/// <summary>
/// A <see cref="Model"/> whose vertex and index data live in Vulkan device-local buffers.
/// </summary>
public class VulkanModel : Model
{
    readonly Vulkan vulkan;
    readonly Buffer vertexBuffer;
    readonly bool hasIndexBuffer;
    readonly bool ownsIndexBuffer;
    readonly Buffer indexBuffer = null!;

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanModel"/> class.
    /// </summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="builder">A model builder for creating the model.</param>
    public VulkanModel(Vulkan vulkan, ModelBuilder builder) : base(builder)
    {
        this.vulkan = vulkan;
        VertexCount = (uint)builder.Vertices.Length;
        var skinned = builder.SkinVertices is { Length: > 0 } skin && skin.Length == builder.Vertices.Length;
        var deforms = skinned || Morphs.Count > 0;
        IsSkinned = skinned;
        var usage = BufferUsageFlags.VertexBufferBit;
        if (deforms)
        {
            usage |= BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit;
        }

        vertexBuffer = Upload(builder.Vertices, usage);
        if (builder.Indices.Length > 0)
        {
            hasIndexBuffer = true;
            ownsIndexBuffer = true;
            indexBuffer = Upload(builder.Indices, BufferUsageFlags.IndexBufferBit);
        }

        if (deforms)
        {
            (DeformBuffer, MorphStart) = UploadDeforms(builder, skinned);
            VertexRanges = RangesOf(builder.Indices);
        }
    }

    (Buffer Buffer, uint MorphStart) UploadDeforms(ModelBuilder builder, bool skinned)
    {
        var words = skinned ? MemoryMarshal.Cast<SkinVertex, uint>(builder.SkinVertices.AsSpan()) : [];
        var deltas = MemoryMarshal.Cast<float, uint>((builder.MorphDeltas ?? []).AsSpan());
        uint[] data = [.. words, .. deltas];
        return (Upload(data.Length > 0 ? data : [0], BufferUsageFlags.StorageBufferBit), (uint)words.Length);
    }

    /// <summary>
    /// Views <paramref name="source"/> with other vertices: its submeshes and index buffer, drawn from
    /// <paramref name="vertices"/>, which this view owns.
    /// </summary>
    /// <param name="source">The model viewed; it must outlive the view.</param>
    /// <param name="vertices">A vertex buffer with the source's vertex count.</param>
    internal VulkanModel(VulkanModel source, Buffer vertices) : base(source)
    {
        vulkan = source.vulkan;
        VertexCount = source.VertexCount;
        vertexBuffer = vertices;
        hasIndexBuffer = source.hasIndexBuffer;
        indexBuffer = source.indexBuffer;
    }

    /// <summary>Whether draws use the index buffer, which decides the indirect command layout.</summary>
    public bool IsIndexed => hasIndexBuffer;

    /// <summary>The number of vertices in the vertex buffer.</summary>
    internal uint VertexCount { get; }

    /// <summary>The vertex buffer; a storage buffer too when the model is skinned or has morph targets.</summary>
    internal Buffer VertexBuffer => vertexBuffer;

    /// <summary>The vertices of the previous frame, when this frame gave the model another pose.</summary>
    internal Buffer? PreviousVertices { get; set; }

    /// <summary>Whether the vertices have joint influences.</summary>
    internal bool IsSkinned { get; }

    /// <summary>
    /// The joint influences of each vertex, then the morph deltas from <see cref="MorphStart"/>; null for a model
    /// with neither.
    /// </summary>
    internal Buffer? DeformBuffer { get; }

    /// <summary>The word of <see cref="DeformBuffer"/> the morph deltas start at.</summary>
    internal uint MorphStart { get; }

    /// <summary>The first and one-past-last vertex each submesh reads; empty without <see cref="DeformBuffer"/>.</summary>
    internal (uint First, uint End)[] VertexRanges { get; } = [];

    (uint First, uint End)[] RangesOf(uint[] indices)
    {
        var ranges = new (uint First, uint End)[SubMeshes.Count];
        for (var i = 0; i < ranges.Length; i++)
        {
            var sub = SubMeshes[i];
            var range = (First: sub.IndexStart, End: sub.IndexStart + sub.IndexCount);
            if (indices.Length > 0)
            {
                range = (uint.MaxValue, 0);
                foreach (var index in indices.AsSpan((int)sub.IndexStart, (int)sub.IndexCount))
                {
                    range = (Math.Min(range.First, index), Math.Max(range.End, index + 1));
                }
            }

            ranges[i] = range;
        }

        return ranges;
    }

    Buffer Upload<T>(T[] data, BufferUsageFlags usage)
        where T : unmanaged
    {
        var instanceSize = (ulong)Unsafe.SizeOf<T>();
        var count = (uint)data.Length;

        using Buffer stagingBuffer =
            new(
                vulkan,
                instanceSize,
                count,
                BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
            );
        _ = stagingBuffer.Map();
        stagingBuffer.WriteToBuffer(data);

        Buffer buffer = new(
            vulkan,
            instanceSize,
            count,
            usage | BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.DeviceLocalBit
        );

        vulkan.Device.CopyBuffer(stagingBuffer.VkBuffer, buffer.VkBuffer, instanceSize * count);
        return buffer;
    }

    /// <summary>
    /// Binds the model's vertex and index buffers to a Vulkan command buffer for rendering.
    /// </summary>
    /// <param name="commandBuffer">The Vulkan command buffer.</param>
    public unsafe void Bind(CommandBuffer commandBuffer)
    {
        var vertexBufferHandle = vertexBuffer.VkBuffer;
        ulong offset = 0;
        vulkan.Vk.CmdBindVertexBuffers(commandBuffer, 0, 1, &vertexBufferHandle, &offset);

        if (hasIndexBuffer)
        {
            vulkan.Vk.CmdBindIndexBuffer(commandBuffer, indexBuffer.VkBuffer, 0, IndexType.Uint32);
        }
    }

    /// <summary>
    /// Draws all submeshes of the model. Equivalent to calling
    /// <see cref="DrawSubMesh(CommandBuffer, int)"/> for each entry in <see cref="Model.SubMeshes"/>.
    /// </summary>
    /// <param name="commandBuffer">The Vulkan command buffer.</param>
    public void Draw(CommandBuffer commandBuffer)
    {
        for (var i = 0; i < SubMeshes.Count; i++)
        {
            DrawSubMesh(commandBuffer, i);
        }
    }

    /// <summary>
    /// Draws the submesh at <paramref name="index"/>. Bind the model and the submesh's
    /// material descriptor sets first.
    /// </summary>
    public void DrawSubMesh(CommandBuffer commandBuffer, int index) => DrawSubMesh(commandBuffer, index, 1, 0);

    /// <summary>
    /// Draws <paramref name="instanceCount"/> instances of the submesh at <paramref name="index"/>; the shader sees
    /// <c>gl_InstanceIndex</c> starting at <paramref name="firstInstance"/>.
    /// </summary>
    public void DrawSubMesh(CommandBuffer commandBuffer, int index, uint instanceCount, uint firstInstance)
    {
        var sub = SubMeshes[index];
        if (hasIndexBuffer)
        {
            vulkan.Vk.CmdDrawIndexed(commandBuffer, sub.IndexCount, instanceCount, sub.IndexStart, 0, firstInstance);
        }
        else
        {
            vulkan.Vk.CmdDraw(commandBuffer, sub.IndexCount, instanceCount, sub.IndexStart, firstInstance);
        }
    }

    /// <summary>Draws one GPU-written command; indexed and non-indexed models use a common 20-byte stride.</summary>
    public void DrawSubMeshIndirect(CommandBuffer commandBuffer, Silk.NET.Vulkan.Buffer commands, ulong offset)
    {
        if (hasIndexBuffer)
        {
            vulkan.Vk.CmdDrawIndexedIndirect(commandBuffer, commands, offset, 1, 20);
        }
        else
        {
            vulkan.Vk.CmdDrawIndirect(commandBuffer, commands, offset, 1, 20);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        vertexBuffer.Dispose();
        DeformBuffer?.Dispose();
        if (ownsIndexBuffer)
        {
            indexBuffer.Dispose();
        }
    }
}
