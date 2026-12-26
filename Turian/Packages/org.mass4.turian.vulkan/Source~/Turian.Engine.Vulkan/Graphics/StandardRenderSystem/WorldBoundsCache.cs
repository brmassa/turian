namespace Turian.Engine.Core;

/// <summary>How one component stood as a shadow caster, to tell when the maps that show it are stale.</summary>
record struct CasterState
{
    /// <summary>The box enclosing every submesh, empty when any of them has unknown bounds.</summary>
    public Bounds Bounds;

    /// <summary>A hash of everything a shadow map shows of the component.</summary>
    public int Signature;

    /// <summary>The <see cref="SkinnedInstance.PoseVersion"/> the maps show; zero for a static model.</summary>
    public int Pose;

    /// <summary>Whether it cast a shadow.</summary>
    public bool Casts;

    /// <summary>The detection run that last saw it; zero while it is not tracked.</summary>
    public long Stamp;
}

/// <summary>Caches a component's matrices and submesh bounds until its model, range or global transform changes.</summary>
sealed class WorldBoundsCache
{
    Model? model;
    Transform transform;
    int start;
    int count;
    long lastFrame = -1;
    bool continues;

    /// <summary>The model-to-world matrix for the cached transform.</summary>
    public Matrix4x4 ModelMatrix { get; private set; }

    /// <summary>The model-to-world matrix of the previous frame, while <see cref="Moved"/>.</summary>
    public Matrix4x4 PreviousModelMatrix { get; private set; }

    /// <summary>
    /// Whether the transform changed since the previous frame; false when there was none, so nothing travels to where
    /// it first appears.
    /// </summary>
    public bool Moved { get; private set; }

    /// <summary>The normal matrix for the cached transform.</summary>
    public Matrix4x4 NormalMatrix { get; private set; }

    /// <summary>The world bounds of the selected submesh range, in range order.</summary>
    public Bounds[] Bounds { get; private set; } = [];

    /// <summary>The first submesh of the cached range.</summary>
    public int Start => start;

    /// <summary>Goes up each time the model, range or transform changes.</summary>
    public int Version { get; private set; }

    /// <summary>What the component looked like when the shadow maps last heard of it.</summary>
    public CasterState Caster;

    /// <summary>Refreshes the selected range when the model, range or cached global transform changes.</summary>
    /// <param name="source">The model drawn.</param>
    /// <param name="global">The node's global transform.</param>
    /// <param name="rangeStart">The first submesh drawn.</param>
    /// <param name="rangeCount">The number of submeshes drawn.</param>
    /// <param name="frame">The number of the frame, which several views may ask in.</param>
    public void Update(Model source, Transform global, int rangeStart, int rangeCount, long frame)
    {
        BeginFrame(frame);
        if (Holds(source, global, rangeStart, rangeCount))
        {
            return;
        }

        Version++;
        Moved = continues && ReferenceEquals(model, source);
        model = source;
        transform = global;
        start = rangeStart;
        count = rangeCount;
        ModelMatrix = global.Matrix4X4();
        NormalMatrix = global.NormalMatrix();
        if (!Moved)
        {
            PreviousModelMatrix = ModelMatrix;
        }

        if (Bounds.Length != count)
        {
            Bounds = new Bounds[count];
        }

        for (var i = 0; i < count; i++)
        {
            Bounds[i] = ModelBoundsUtility.ToWorldBounds(source.SubMeshes[start + i].Bounds, ModelMatrix);
        }
    }

    bool Holds(Model source, Transform global, int rangeStart, int rangeCount) =>
        ReferenceEquals(model, source) && transform == global && start == rangeStart && count == rangeCount;

    void BeginFrame(long frame)
    {
        if (frame != lastFrame)
        {
            continues = frame == lastFrame + 1;
            lastFrame = frame;
            Moved = false;
            PreviousModelMatrix = ModelMatrix;
        }
    }
}
