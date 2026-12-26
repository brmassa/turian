namespace Turian.Engine.Core;

/// <summary>The six planes of a view's frustum, stored inline so a view allocates nothing.</summary>
[InlineArray(6)]
struct FrustumPlanes
{
    Plane first;
}

/// <summary>One camera a pass renders from: a shadow cascade, a cube face, a probe or the camera itself.</summary>
readonly struct SceneView
{
    /// <summary>World to view space.</summary>
    public Matrix4x4 View { get; }

    /// <summary>View to clip space.</summary>
    public Matrix4x4 Projection { get; }

    /// <summary>The camera position.</summary>
    public Vector3 Position { get; }

    /// <summary>The direction the camera looks.</summary>
    public Vector3 Front { get; }

    /// <summary>The pixels of the attachment the view draws into.</summary>
    public Rect2D Viewport { get; }

    /// <summary>The inward-facing world-space planes geometry is culled against.</summary>
    public readonly FrustumPlanes Planes;

    // A box is too small when its squared radius is under this, times the squared distance in a perspective view.
    readonly float smallest;
    readonly bool perspective;

    /// <summary>
    /// Builds a view and its frustum. <paramref name="keepNearGeometry"/> drops the near plane from culling, for a
    /// directional shadow view whose depth clamp keeps casters in front of it. <paramref name="minPixels"/> skips
    /// geometry whose bounding sphere covers a smaller radius than that in the viewport; 0 draws everything.
    /// </summary>
    public SceneView(Matrix4x4 view, Matrix4x4 projection, Vector3 position, Vector3 front, Rect2D viewport,
        bool keepNearGeometry = false, float minPixels = 0f)
    {
        View = view;
        Projection = projection;
        Position = position;
        Front = front;
        Viewport = viewport;
        var planes = default(FrustumPlanes);
        GeometryUtility.CalculateFrustumPlanes(view * projection, planes);
        if (keepNearGeometry)
        {
            // A plane with no normal and a positive distance accepts every box.
            planes[4] = new Plane(Vector3.Zero, 1f);
        }

        Planes = planes;
        perspective = MathF.Abs(projection.M34) > 0.5f;
        // Pixels per metre, at one metre from a perspective camera.
        var scale = MathF.Abs(projection.M22) * viewport.Extent.Height * 0.5f;
        var limit = scale > 0f ? minPixels / scale : 0f;
        smallest = limit * limit;
    }

    /// <summary>Whether a box is worth drawing here: inside the frustum and not too small to show.</summary>
    public bool Sees(in Bounds bounds)
    {
        if (!GeometryUtility.TestPlanesAabb(Planes, bounds))
        {
            return false;
        }

        if (smallest <= 0f || bounds.IsEmpty)
        {
            return true;
        }

        var distance = perspective ? Vector3.DistanceSquared(bounds.Center, Position) : 1f;
        return bounds.Size.LengthSquared() * 0.25f >= smallest * distance;
    }
}
