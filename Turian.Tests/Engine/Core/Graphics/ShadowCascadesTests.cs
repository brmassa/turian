namespace Turian.Tests;

/// <summary>Checks the directional shadow fit and the choice of shadowed point lights.</summary>
public sealed class ShadowCascadesTests
{
    const int MapSize = 2048;
    static readonly Vector3 Sun = Vector3.Normalize(new Vector3(0.4f, -1f, 0.3f));

    static Matrix4x4 Projection(bool orthographic, float far = 1000f)
    {
        if (orthographic)
        {
            return Matrix4x4.CreateOrthographicOffCenter(-8f, 12f, 6f, -5f, 0.1f, far);
        }

        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 16f / 9f, 0.1f, far);
        projection.M22 = -projection.M22;
        return projection;
    }

    static Matrix4x4 View(Vector3 position, float yaw, float pitch = -0.3f) =>
        Matrix4x4.CreateLookAt(position,
            position + Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f)),
            Vector3.UnitY);

    static ShadowCascade[] Fit(Matrix4x4 view, Matrix4x4 projection, Vector3 light, float distance = 100f)
    {
        var cascades = new ShadowCascade[ShadowCascades.Count];
        ShadowCascades.Fit(view, projection, light, distance, MapSize, cascades);
        return cascades;
    }

    static Vector3 Clip(in ShadowCascade cascade, Vector3 world) =>
        Vector3.Transform(world, cascade.View * cascade.Projection);

    /// <summary>Every corner of each frustum slice lands inside that slice's map.</summary>
    [Theory]
    [InlineData(false, 0.4f, -1f, 0.3f, 1000f)]
    [InlineData(true, 0.4f, -1f, 0.3f, 1000f)]
    [InlineData(false, 0f, -1f, 0f, 1000f)]
    [InlineData(false, 0f, 1f, 0f, 1000f)]
    [InlineData(false, 1f, -0.2f, 0f, 40f)]
    public void SliceCornersLieInsideTheirCascade(bool orthographic, float x, float y, float z, float far)
    {
        var view = View(new Vector3(13f, 4f, -27f), 0.7f);
        var projection = Projection(orthographic, far);
        var cascades = Fit(view, projection, new Vector3(x, y, z));
        var (near, end) = ShadowCascades.Range(projection, 100f);
        Assert.Equal(0.1f, near, 0.001f);
        Assert.Equal(MathF.Min(100f, far), end, 0.2f);
        Matrix4x4.Invert(view, out var toWorld);
        Matrix4x4.Invert(projection, out var toView);

        for (var i = 0; i < ShadowCascades.Count; i++)
        {
            for (var corner = 0; corner < 8; corner++)
            {
                var ndc = new Vector2((corner & 1) * 2 - 1, (corner & 2) - 1);
                var a = Unproject(new Vector3(ndc, 0f), toView);
                var b = Unproject(new Vector3(ndc, 1f), toView);
                var depth = ShadowCascades.Split(i + (corner >> 2), near, end);
                var point = Vector3.Lerp(a, b, (depth + a.Z) / (a.Z - b.Z));
                var clip = Clip(cascades[i], Vector3.Transform(point, toWorld));

                Assert.InRange(clip.X, -1f, 1f);
                Assert.InRange(clip.Y, -1f, 1f);
                Assert.InRange(clip.Z, 0f, 1f);
            }
        }
    }

    static Vector3 Unproject(Vector3 ndc, Matrix4x4 inverse)
    {
        var point = Vector4.Transform(new Vector4(ndc, 1f), inverse);
        return new Vector3(point.X, point.Y, point.Z) / point.W;
    }

    /// <summary>Moving or turning the camera slides each map by whole texels and keeps its size.</summary>
    [Fact]
    public void CameraMotionMovesMapsByWholeTexels()
    {
        var projection = Projection(false);
        var first = Fit(View(new Vector3(5f, 2f, 9f), 0f), projection, Sun);
        for (var step = 1; step <= 20; step++)
        {
            var position = new Vector3(5f + step * 0.013f, 2f + step * 0.007f, 9f - step * 0.011f);
            var next = Fit(View(position, step * 0.05f), projection, Sun);
            for (var i = 0; i < ShadowCascades.Count; i++)
            {
                Assert.Equal(first[i].TexelSize, next[i].TexelSize);
                var moved = (Clip(next[i], Vector3.Zero) - Clip(first[i], Vector3.Zero)) * (MapSize / 2f);
                Assert.Equal(MathF.Round(moved.X), moved.X, 0.02f);
                Assert.Equal(MathF.Round(moved.Y), moved.Y, 0.02f);
            }
        }
    }

    /// <summary>A caster 50 m towards the light stays in front of the near plane.</summary>
    [Fact]
    public void KeepsCastersTowardsTheLight()
    {
        var capture = ShadowCascades.FitSphere(new Vector3(3f, 1f, 2f), 20f, Sun, MapSize);
        var clip = Clip(capture, new Vector3(3f, 1f, 2f) - Sun * 70f);

        Assert.InRange(clip.Z, 0f, 1f);
        Assert.InRange(capture.DepthRange - ShadowCascades.CasterReach, 40f, 70f);
        Assert.InRange(MathF.Abs(Clip(capture, new Vector3(23f, 1f, 2f)).X), 0f, 0.98f);
    }

    /// <summary>The strongest casting lights at the camera win, ties keep slot order.</summary>
    [Fact]
    public void SelectsTheMostInfluentialPointLights()
    {
        (Vector3, float, bool)[] lights =
        [
            (new Vector3(10f, 0f, 0f), 1f, true),
            (new Vector3(2f, 0f, 0f), 1f, true),
            (Vector3.Zero, 9f, false),
            (new Vector3(0f, 2f, 0f), 1f, true),
            (Vector3.Zero, 0f, true),
            (new Vector3(10f, 0f, 0f), 400f, true),
            (new Vector3(0f, 0f, 3f), 1f, true),
            (new Vector3(0f, 0f, 20f), 1f, true),
        ];
        Span<int> slots = stackalloc int[ShadowCascades.MaxShadowedPointLights];

        var count = ShadowCascades.SelectPointLights(lights, Vector3.Zero, slots);

        Assert.Equal(4, count);
        Assert.Equal([5, 1, 3, 6], slots.ToArray());
        Assert.Equal(20f, ShadowCascades.PointFarPlane(4f));
        Assert.Equal(1f, ShadowCascades.PointFarPlane(0f));
    }
}
