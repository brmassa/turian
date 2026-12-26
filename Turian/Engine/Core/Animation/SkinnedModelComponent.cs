namespace Turian.Engine.Core;

/// <summary>
/// Draws a mesh deformed by morph targets and by the nodes of a skeleton. The nodes are the joints, so anything that
/// moves them — an <see cref="AnimatorComponent"/>, physics or a script — moves the mesh.
/// </summary>
[ComponentContextMenu("Rendering/Skinned Model")]
[TypeId("ffc60313-e9fb-5bbe-adfb-a39408d73ab2")]
[PublicAPI]
public partial class SkinnedModelComponent : ModelComponent
{
    /// <summary>Gets or sets the joints that deform the mesh.</summary>
    public AssetReference<SkinAsset>? Skin { get; set; }

    /// <summary>Gets or sets the node the skeleton's nodes are found under, by name; the model's root.</summary>
    public Node? SkeletonRoot { get; set; }

    SkinAsset? skin;
    SkeletonAsset? skeleton;
    Guid skinId;
    int assetVersion;
    Node?[] joints = [];
    Node? boundRoot;

    /// <summary>Gets the number of joints of the resolved skin, or 0 while <see cref="TryBind"/> has not succeeded.</summary>
    [JsonIgnore, Hide]
    public int JointCount => skeleton is null ? 0 : skin!.Joints.Count;

    /// <summary>
    /// Resolves the skin and finds its joint nodes, again whenever the skin, the root or a destroyed joint node
    /// changes. A call that changes nothing allocates nothing.
    /// </summary>
    /// <returns><c>true</c> when the skin and its skeleton are resolved and the component is on a node.</returns>
    public bool TryBind()
    {
        ResolveSkin();
        if (skeleton is null || Node is not { } node)
        {
            return false;
        }

        var root = SkeletonRoot is { IsDestroyed: false } assigned ? assigned : DefaultRoot(node);
        if (!ReferenceEquals(root, boundRoot) || HasDestroyedJoint())
        {
            BindJoints(root, skeleton);
        }

        return true;
    }

    void BindJoints(Node root, SkeletonAsset target)
    {
        var bound = SkeletonBinding.Bind(root, target);
        joints = new Node?[skin!.Joints.Count];
        for (var i = 0; i < joints.Length; i++)
        {
            var index = skin.Joints[i];
            joints[i] = index >= 0 && index < bound.Length ? bound[index] : null;
        }

        boundRoot = root;
    }

    /// <summary>
    /// Writes the matrix of each joint that takes a bind-pose vertex to its posed place in this node's space. A joint
    /// without a node gets the identity, which leaves its vertices in the bind pose.
    /// </summary>
    /// <param name="destination">At least <see cref="JointCount"/> matrices.</param>
    public void WriteJointMatrices(Span<Matrix4x4> destination)
    {
        var count = JointCount;
        var toMesh = WorldToMesh();
        for (var i = 0; i < count; i++)
        {
            destination[i] = joints[i] is { } joint && i < skin!.InverseBinds.Count
                ? skin.InverseBinds[i] * joint.GlobalTransform.Matrix4X4() * toMesh
                : Matrix4x4.Identity;
        }
    }

    /// <summary>Gets the bounds of the posed mesh in this node's space, from the bounds each joint moves.</summary>
    /// <param name="morphRadius">How far morph targets may move a vertex from its bind place.</param>
    /// <returns>The bounds, or <see cref="Bounds.Empty"/> when the skin records none.</returns>
    public Bounds ComputePosedBounds(float morphRadius = 0)
    {
        var bounds = Bounds.Empty;
        var count = Math.Min(JointCount, skin?.JointBounds.Count ?? 0);
        var toMesh = WorldToMesh();
        for (var i = 0; i < count; i++)
        {
            var local = MorphedJointBounds(i, morphRadius);
            if (joints[i] is { } joint)
            {
                bounds = bounds.Encapsulate(
                    ModelBoundsUtility.ToWorldBounds(local, joint.GlobalTransform.Matrix4X4() * toMesh));
            }
            else if (i < skin!.InverseBinds.Count && Matrix4x4.Invert(skin.InverseBinds[i], out var bind))
            {
                bounds = bounds.Encapsulate(ModelBoundsUtility.ToWorldBounds(local, bind));
            }
        }

        return bounds;
    }

    Bounds MorphedJointBounds(int i, float morphRadius)
    {
        var local = skin!.JointBounds[i];
        if (!(morphRadius > 0) || local.IsEmpty || i >= skin.InverseBinds.Count)
        {
            return local;
        }

        // Joint bounds are in joint space, so the radius is scaled into it.
        var margin = new Vector3(morphRadius * LongestAxis(skin.InverseBinds[i]));
        return new Bounds(local.Min - margin, local.Max + margin);
    }

    static float LongestAxis(Matrix4x4 m) => MathF.Sqrt(MathF.Max(
        new Vector3(m.M11, m.M12, m.M13).LengthSquared(), MathF.Max(
            new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));

    static Node DefaultRoot(Node node)
    {
        var top = node;
        for (var current = node; current is not null; current = current.Parent)
        {
            if (current.GetComponent<AnimatorComponent>() is not null)
            {
                return current;
            }

            top = current;
        }

        return top;
    }

    Matrix4x4 WorldToMesh() =>
        Node is { } node && Matrix4x4.Invert(node.GlobalTransform.Matrix4X4(), out var inverse)
            ? inverse
            : Matrix4x4.Identity;

    bool HasDestroyedJoint()
    {
        foreach (var joint in joints)
        {
            if (joint is { IsDestroyed: true })
            {
                return true;
            }
        }

        return false;
    }

    void ResolveSkin()
    {
        var id = Skin?.AssetId ?? Guid.Empty;
        if (Assets is not { } assets)
        {
            return;
        }

        var version = AnimationAssetCache.Of(assets).Version;
        if (id == skinId && version == assetVersion)
        {
            return;
        }

        skinId = id;
        assetVersion = version;
        skin = SkinAsset.Resolve(assets, id);
        skeleton = skin?.Skeleton is { IsEmpty: false } reference
            ? SkeletonAsset.Resolve(assets, reference.AssetId)
            : null;
        joints = [];
        boundRoot = null;
    }
}
