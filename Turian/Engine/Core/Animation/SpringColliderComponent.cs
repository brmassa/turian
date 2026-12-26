namespace Turian.Engine.Core;

/// <summary>A sphere or capsule that keeps the <see cref="SpringBoneComponent"/> chains of its character out.</summary>
[ComponentContextMenu("Animation/Spring Collider")]
[TypeId("84d0186b-b37c-4c37-a475-d1867c4de695")]
[PublicAPI]
public class SpringColliderComponent : Component
{
    /// <summary>Gets or sets the radius, in this node's scale.</summary>
    public float Radius { get; set; } = 0.1f;

    /// <summary>Gets or sets the centre, in this node's axes.</summary>
    public Vector3 Offset { get; set; }

    /// <summary>Gets or sets where a capsule's other end lies from <see cref="Offset"/>; zero makes a sphere.</summary>
    public Vector3 Length { get; set; }

    // Moves a ball out of the shape, along the shortest way.
    internal Vector3 PushOut(Vector3 center, float radius)
    {
        if (Node is not { } node || !IsActive || !node.IsActiveInHierarchy)
        {
            return center;
        }

        var place = node.GlobalTransform;
        var start = place.Position + Vector3.Transform(Offset * place.Scale, place.Orientation);
        var line = Vector3.Transform(Length * place.Scale, place.Orientation);
        var along = line.LengthSquared() > 0
            ? Math.Clamp(Vector3.Dot(center - start, line) / line.LengthSquared(), 0, 1)
            : 0;
        var from = center - (start + (line * along));
        var scale = Vector3.Abs(place.Scale);
        var apart = (Radius * Math.Max(scale.X, Math.Max(scale.Y, scale.Z))) + radius;
        var distance = from.Length();
        return distance < apart && distance > 0 ? center + (from * ((apart / distance) - 1)) : center;
    }
}
