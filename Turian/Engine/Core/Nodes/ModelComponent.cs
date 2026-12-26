namespace Turian.Engine.Core;

/// <summary>
/// Reusable model rendering behavior that can be attached to any <see cref="Node"/>.
/// </summary>
[ComponentContextMenu("Rendering/Model")]
[TypeId("9acb4142-14f8-5681-bd8b-d35fddd41ed1")]
[PublicAPI]
public partial class ModelComponent : Component, IDisposable
{
    /// <summary>
    /// Gets or sets the model asset reference. Every submesh of the model is drawn.
    /// </summary>
    [JsonPropertyName("Model")]
    public AssetReference<ModelAsset>? Model { get; set; }

    /// <summary>
    /// Gets or sets the mesh asset reference. When set it takes precedence over
    /// <see cref="Model"/>, and only the mesh's submesh range is drawn.
    /// </summary>
    [JsonPropertyName("Mesh")]
    public AssetReference<MeshAsset>? Mesh { get; set; }

    /// <summary>
    /// Gets or sets the per-submesh material overrides, Unity's
    /// <c>MeshRenderer.sharedMaterials[]</c> equivalent. Index order matches the model's
    /// submeshes; a null or missing entry uses the material the importer derived from the
    /// source file for that submesh.
    /// </summary>
    public List<AssetReference<MaterialAsset>?> Materials { get; set; } = [];

    /// <summary>
    /// Gets or sets a linear tint multiplied into the material's base color. It travels as per-instance data, so
    /// models that differ only in color still draw in one instanced batch.
    /// </summary>
    public Color Color { get; set; } = Color.White;

    /// <summary>Gets or sets four free per-instance values passed to the shader unchanged.</summary>
    public Vector4 CustomData { get; set; }

    /// <summary>Gets or sets whether the model blocks light.</summary>
    public bool CastShadows { get; set; } = true;

    Model? model;
    MeshAsset? meshAsset;
    Guid meshAssetId;
    Guid loadedModelAssetId;
    bool loadFailed;

    /// <summary>
    /// Gets or sets a model to draw instead of resolving <see cref="Model"/>/<see cref="Mesh"/>.
    /// Runtime-only — never serialized — for editor tooling that renders a procedural mesh with no
    /// backing asset, such as the material preview's display quad.
    /// </summary>
    [JsonIgnore, Hide]
    public Model? ModelOverride { get; set; }

    /// <summary>The render device bound to this scene, or <c>null</c> in a non-rendering host.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public IRenderDevice? RenderDevice { get; private set; }

    /// <summary>The asset database the model and mesh are read from, or <c>null</c> outside a project.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public AssetDatabase? Assets { get; private set; }

    /// <summary>
    /// Gets the loaded runtime model.
    /// </summary>
    /// <remarks>
    /// Caches the resolved model, keyed by the asset id it was built from, so pointing
    /// <see cref="Model"/> or <see cref="Mesh"/> somewhere else — the inspector assigning one, a
    /// script swapping one mid-session — takes effect on the next frame. Returns null in a host without a
    /// render device. A load that reaches the asset and fails is attempted once
    /// per id: the component returns null from then on, until the reference changes again.
    /// </remarks>
    [JsonIgnore, Hide]
    public Model? ModelInstance
    {
        get
        {
            if (ModelOverride is not null)
            {
                return ModelOverride;
            }

            var modelAssetId = ResolveModelAssetId();

            if (modelAssetId != loadedModelAssetId)
            {
                model = null;
                loadFailed = false;
                loadedModelAssetId = modelAssetId;
            }

            if (model is not null)
            {
                return model;
            }

            if (loadFailed || modelAssetId == Guid.Empty)
            {
                return null;
            }

            if (RenderDevice is not { } device || Assets is not { } assets)
            {
                return null;
            }

            model = device.GetModel(modelAssetId, assets);
            loadFailed = model is null;
            return model;
        }
    }

    /// <summary>
    /// Gets the id of the model asset this component draws from, or <see cref="Guid.Empty"/>
    /// when neither reference resolves.
    /// </summary>
    [JsonIgnore, Hide]
    public Guid ModelAssetId => ResolveModelAssetId();

    /// <summary>
    /// Gets the submesh range this component draws.
    /// </summary>
    /// <param name="start">Index of the first submesh to draw.</param>
    /// <param name="count">Number of consecutive submeshes to draw.</param>
    /// <returns><c>true</c> when a <see cref="Mesh"/> narrows the range; <c>false</c> to draw the whole model.</returns>
    public bool TryGetSubMeshRange(out int start, out int count)
    {
        _ = ResolveModelAssetId();

        if (meshAsset is null)
        {
            start = 0;
            count = 0;
            return false;
        }

        start = (int)meshAsset.SubMeshStart;
        count = (int)meshAsset.SubMeshCount;
        return true;
    }

    /// <summary>
    /// Releases this component's reference to the cached model.
    /// </summary>
    public void Dispose()
    {
        model = null;
        meshAsset = null;
        meshAssetId = Guid.Empty;
        loadedModelAssetId = Guid.Empty;
        loadFailed = false;
        GC.SuppressFinalize(this);
    }

    /// <summary>Gets the metadata of <see cref="Mesh"/>, or <c>null</c> without one.</summary>
    private protected MeshAsset? ResolvedMesh
    {
        get
        {
            _ = ResolveModelAssetId();
            return meshAsset;
        }
    }

    Guid ResolveModelAssetId()
    {
        if (Mesh is { IsEmpty: false })
        {
            if (meshAssetId != Mesh.AssetId)
            {
                meshAsset = Assets is { } assets ? MeshAsset.Resolve(assets, Mesh.AssetId) : null;
                meshAssetId = Mesh.AssetId;
            }

            return meshAsset?.Model?.AssetId ?? Guid.Empty;
        }

        meshAsset = null;
        meshAssetId = Guid.Empty;
        return Model is { IsEmpty: false } ? Model.AssetId : Guid.Empty;
    }
}
