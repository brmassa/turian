namespace Turian.Engine.Core;

/// <summary>
/// The cameras of the six faces of a cube map, in Vulkan layer order +X, -X, +Y, -Y, +Z, -Z, so that sampling the
/// cube along a direction returns what was rendered along it.
/// </summary>
static class CubeFaces
{
    /// <summary>The faces of a cube.</summary>
    public const int Count = 6;

    /// <summary>The direction a face's camera looks.</summary>
    public static Vector3 Forward(int face) => face switch
    {
        0 => Vector3.UnitX,
        1 => -Vector3.UnitX,
        2 => Vector3.UnitY,
        3 => -Vector3.UnitY,
        4 => Vector3.UnitZ,
        _ => -Vector3.UnitZ,
    };

    /// <summary>The view matrix of a face's camera at <paramref name="position"/>.</summary>
    public static Matrix4x4 View(Vector3 position, int face)
    {
        // The texture axes of Vulkan's cube face table. The basis is mirrored, which only affects triangle winding.
        var (right, down) = face switch
        {
            0 => (-Vector3.UnitZ, -Vector3.UnitY),
            1 => (Vector3.UnitZ, -Vector3.UnitY),
            2 => (Vector3.UnitX, Vector3.UnitZ),
            3 => (Vector3.UnitX, -Vector3.UnitZ),
            4 => (Vector3.UnitX, -Vector3.UnitY),
            _ => (-Vector3.UnitX, -Vector3.UnitY),
        };
        var up = -down;
        var back = -Forward(face);
        return new Matrix4x4(
            right.X, up.X, back.X, 0f,
            right.Y, up.Y, back.Y, 0f,
            right.Z, up.Z, back.Z, 0f,
            -Vector3.Dot(right, position), -Vector3.Dot(up, position), -Vector3.Dot(back, position), 1f);
    }

    /// <summary>The 90 degree projection every face uses, with the engine's flipped Y.</summary>
    public static Matrix4x4 Projection(float near, float far)
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1f, near, far);
        projection.M22 = -projection.M22;
        return projection;
    }
}
