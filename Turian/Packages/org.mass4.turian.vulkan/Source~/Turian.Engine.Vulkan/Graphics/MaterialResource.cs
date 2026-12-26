namespace Turian.Engine.Core;

/// <summary>
/// Per-material GPU resource: a descriptor set bound at set=1 holding the PBR factor
/// UBO and the five PBR texture samplers. Built once per <see cref="MaterialAsset"/>
/// from a fully-hydrated source asset; cached on <see cref="MaterialAssetContent.GetContent(MaterialAsset, MaterialDescriptorContext)"/>.
/// </summary>
public sealed class MaterialResource : IDisposable
{
    readonly Buffer ubo;
    DescriptorSet descriptorSet;

    /// <summary>The descriptor set bound at set=1 during a draw using this material.</summary>
    public DescriptorSet DescriptorSet => descriptorSet;

    /// <summary>True when draws of this material are alpha-blended, so they use the transparent pipeline.</summary>
    public bool Blended { get; }

    /// <summary>True when fragments below the material's alpha cutoff are discarded.</summary>
    public bool Masked { get; }

    /// <summary>The baked surface program this material draws with, or null when it uses the standard shader.</summary>
    public SurfaceProgram? SurfaceProgram { get; }

    /// <summary>A hash of the surface program's bytes, so materials with the same program share one pipeline.</summary>
    public string? SurfaceKey { get; }

    /// <summary>The baked decal program this material projects with, or null when the material is not a decal.</summary>
    public DecalProgram? DecalProgram { get; }

    /// <summary>
    /// Builds a descriptor set for the given material. Texture references resolve through
    /// <see cref="TextureAssetContent.GetContent(TextureAsset, Vulkan, AssetDatabase)"/>; empty or unresolved slots bind the matching
    /// <see cref="DefaultTextures"/> entry.
    /// </summary>
    public MaterialResource(MaterialDescriptorContext context, MaterialAsset material)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(material);

        // The normal map's convention travels on the texture asset, not the material, so it has to
        // be resolved before the UBO is written.
        var normalAsset = material.NormalTexture?.Resolve(context.Assets);

        Blended = material.AlphaMode == AlphaMode.Blend;
        Masked = material.AlphaMode == AlphaMode.Mask;
        SurfaceProgram = material.SurfaceProgram;
        SurfaceKey = SurfaceProgram is { } program ? HashProgram(program) : null;
        if (SurfaceProgram is { Depth: null })
        {
            Log.Logger.LogWarning(
                "The material {Material} has a shader graph program without a depth stage. Bake its graph again: "
                + "older programs tone map their own colour and the scene is tone mapped once more.", material.Id);
        }

        DecalProgram = material.DecalProgram;
        var uboData = new MaterialPbrUbo
        {
            BaseColorFactor = material.BaseColorFactor,
            EmissiveFactor = new Vector4(material.EmissiveFactor.X, material.EmissiveFactor.Y, material.EmissiveFactor.Z, 0f),
            MetallicFactor = material.MetallicFactor,
            RoughnessFactor = material.RoughnessFactor,
            OcclusionStrength = 1f,
            FlipGreenChannel = normalAsset?.FlipGreenChannel == true ? 1f : 0f,
            // y flags blended materials, so a surface program writes its opacity only where blending uses it.
            Alpha = new Vector4(material.AlphaMode == AlphaMode.Mask ? material.AlphaCutoff : 0f, Blended ? 1f : 0f, 0f, 0f),
        };

        ubo = new Buffer(
            context.Vulkan,
            instanceSize: (ulong)Unsafe.SizeOf<MaterialPbrUbo>(),
            instanceCount: 1,
            BufferUsageFlags.UniformBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _ = ubo.Map();
        ubo.WriteToBuffer(uboData);

        var baseColor = ResolveTexture(context, material.BaseColorTexture, context.Defaults.White);
        var metallicRoughness = ResolveTexture(
            context,
            material.MetallicRoughnessTexture,
            context.Defaults.LinearWhite,
            unresolved: context.Defaults.Dielectric);
        var normal = normalAsset?.GetContent(context.Vulkan, context.Assets) ?? context.Defaults.FlatNormal;
        var occlusion = ResolveTexture(context, material.OcclusionTexture, context.Defaults.LinearWhite);
        var emissive = ResolveTexture(
            context, material.EmissiveTexture, context.Defaults.White, unresolved: context.Defaults.Black);

        var writer = new DescriptorSetWriter(context.Vulkan.Vk, context.Vulkan.Device, context.SetLayout)
            .WriteBuffer(MaterialDescriptorContext.UboBinding, ubo.DescriptorInfo())
            .WriteImage(MaterialDescriptorContext.BaseColorBinding, baseColor.DescriptorInfo)
            .WriteImage(MaterialDescriptorContext.MetallicRoughnessBinding, metallicRoughness.DescriptorInfo)
            .WriteImage(MaterialDescriptorContext.NormalBinding, normal.DescriptorInfo)
            .WriteImage(MaterialDescriptorContext.OcclusionBinding, occlusion.DescriptorInfo)
            .WriteImage(MaterialDescriptorContext.EmissiveBinding, emissive.DescriptorInfo);

        if (!context.AllocateSet(writer, ref descriptorSet))
        {
            throw new VulkanException("Vulkan: failed to allocate per-material descriptor set");
        }
    }

    static string HashProgram(SurfaceProgram program)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(program.Fragment);
        if (program.Vertex is { } vertex)
        {
            hash.AppendData(vertex);
        }

        if (program.Depth is { } depth)
        {
            hash.AppendData(depth);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Resolves a texture slot to an uploaded texture.
    /// </summary>
    /// <param name="context">The context holding the asset database and the fallback textures.</param>
    /// <param name="reference">The material's reference for this slot.</param>
    /// <param name="fallback">Texture bound when the slot declares no reference.</param>
    /// <param name="unresolved">
    /// Texture bound when the slot declares a reference that could not be read.
    /// Defaults to <paramref name="fallback"/>.
    /// </param>
    static Texture ResolveTexture(
        MaterialDescriptorContext context,
        AssetReference<TextureAsset>? reference,
        Texture fallback,
        Texture? unresolved = null)
    {
        if (reference is null || reference.IsEmpty)
        {
            return fallback;
        }

        var resolved = reference.Resolve(context.Assets);
        return resolved?.GetContent(context.Vulkan, context.Assets) ?? unresolved ?? fallback;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ubo.Dispose();
    }
}
