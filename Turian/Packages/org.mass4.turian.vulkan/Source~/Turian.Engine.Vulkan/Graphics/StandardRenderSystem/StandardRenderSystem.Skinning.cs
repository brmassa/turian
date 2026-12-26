namespace Turian.Engine.Core;

/// <summary>Skinned and morphed models of the standard render system: each is drawn from its own posed vertices.</summary>
public partial class StandardRenderSystem
{
    SkinningPass? skinning;

    // The posed view of a deformed component's model. Without a usable skin or morph targets it stays static.
    SkinnedInstance? Skin(ModelComponent component, VulkanModel model, Matrix4x4 modelMatrix, int start, int end)
    {
        if (component is not SkinnedModelComponent skinned || model.DeformBuffer is null || start >= end)
        {
            return null;
        }

        var morphs = model.MorphsAt(start);
        var posed = IsPosed(skinned, model);
        if (!posed && morphs is null)
        {
            return null;
        }

        var local = PosedBounds(skinned, model, morphs, posed, start, end);
        skinning ??= new SkinningPass(vulkan, retired);
        var instance = skinning.Get(skinned, model, morphs);
        instance.SelectSubMeshes(start, end);
        instance.WorldBounds = ModelBoundsUtility.ToWorldBounds(local, modelMatrix);
        return instance;
    }

    static bool IsPosed(SkinnedModelComponent skinned, VulkanModel model) =>
        model.IsSkinned && skinned.TryBind() && skinned.JointCount > 0;

    // The deformed model's box in mesh space; without joint bounds, the morphed submeshes' own.
    static Bounds PosedBounds(SkinnedModelComponent skinned, VulkanModel model, MeshMorphs? morphs, bool posed,
        int start, int end)
    {
        var radius = morphs is null ? 0 : SkinnedInstance.MorphRadius(skinned, morphs);
        var local = posed ? skinned.ComputePosedBounds(radius) : Bounds.Empty;
        if (!local.IsEmpty || morphs is null)
        {
            return local;
        }

        for (var i = start; i < end; i++)
        {
            local = local.Encapsulate(model.SubMeshes[i].Bounds);
        }

        return new Bounds(local.Min - new Vector3(radius), local.Max + new Vector3(radius));
    }
}
