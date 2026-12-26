namespace Turian.Engine.Core;

/// <summary>One directional shadow map's light view, and the sizes the shader scales its bias and filter with.</summary>
/// <param name="View">World to light view space.</param>
/// <param name="Projection">Light view space to clip space, depth 0..1.</param>
/// <param name="TexelSize">World size of one map texel, in metres.</param>
/// <param name="DepthRange">Metres between the near and far planes.</param>
readonly record struct ShadowCascade(
    Matrix4x4 View, Matrix4x4 Projection, float TexelSize, float DepthRange);

/// <summary>Fits the directional shadow maps to a camera and picks the point lights that get a shadow cube.</summary>
static class ShadowCascades
{
    /// <summary>Cascades fitted to the camera.</summary>
    public const int Count = 4;

    /// <summary>Point lights that can cast shadows at once.</summary>
    public const int MaxShadowedPointLights = 4;

    /// <summary>
    /// Metres the near plane sits beyond the covered sphere, towards the light; depth clamp flattens farther casters
    /// that are still drawn.
    /// </summary>
    public const float CasterReach = 100f;

    const float SplitLambda = 0.75f;

    /// <summary>
    /// View depth where cascade <paramref name="index"/> of <paramref name="count"/> starts; index
    /// <paramref name="count"/> is the end.
    /// </summary>
    public static float Split(int index, float near, float far, int count = Count)
    {
        if (index <= 0)
        {
            return near;
        }

        var start = MathF.Min(MathF.Max(near, 0.1f), far * 0.5f);
        var t = index / (float)count;
        var logarithmic = start * MathF.Pow(far / start, t);
        var uniform = start + (far - start) * t;
        return float.Lerp(uniform, logarithmic, SplitLambda);
    }

    /// <summary>The camera's near depth and the depth where its shadows end.</summary>
    public static (float Near, float Far) Range(in Matrix4x4 projection, float shadowDistance)
    {
        var perspective = MathF.Abs(projection.M34) > 0.5f;
        var near = projection.M43 / projection.M33;
        var far = (perspective ? projection.M43 : projection.M43 - 1f)
            / (perspective ? projection.M33 + 1f : projection.M33);
        return (near, MathF.Max(MathF.Min(shadowDistance, far), near + 0.1f));
    }

    /// <summary>
    /// Fills the camera cascades, as many as <paramref name="cascades"/> holds, the last ending where shadows do. Each covers a sphere around its frustum slice, so its size does not change as the
    /// camera turns, and moves in whole texels, so shadow edges do not shimmer.
    /// </summary>
    public static void Fit(in Matrix4x4 view, in Matrix4x4 projection, Vector3 lightDirection, float shadowDistance,
        int mapSize, Span<ShadowCascade> cascades)
    {
        Matrix4x4.Invert(view, out var toWorld);
        var (near, far) = Range(projection, shadowDistance);
        for (var i = 0; i < cascades.Length; i++)
        {
            double sliceNear = Split(i, near, far, cascades.Length);
            double sliceFar = Split(i + 1, near, far, cascades.Length);
            var (nearX, nearY, nearSquared) = Slice(projection, sliceNear);
            var (farX, farY, farSquared) = Slice(projection, sliceFar);

            // The centre lies on the slice's axis, as far from the near corners as from the far ones.
            double axisX = farX - nearX, axisY = farY - nearY, axisZ = sliceNear - sliceFar;
            var length = axisX * axisX + axisY * axisY + axisZ * axisZ;
            var t = Math.Clamp((length + farSquared - nearSquared) / (2 * length), 0, 1);
            var radius = Math.Sqrt(Math.Max(t * t * length + nearSquared, (1 - t) * (1 - t) * length + farSquared));
            var centre = new Vector3((float)(nearX + axisX * t), (float)(nearY + axisY * t),
                (float)(-sliceNear + axisZ * t));

            // The far cascades move in larger steps, so a moving camera seldom redraws them.
            cascades[i] = Build(Vector3.Transform(centre, toWorld), radius, lightDirection, mapSize,
                i >= 2 ? mapSize / 8 : 1);
        }
    }

    /// <summary>A map covering a sphere, for views that look every way, such as probe captures.</summary>
    public static ShadowCascade FitSphere(Vector3 centre, float radius, Vector3 lightDirection, int mapSize) =>
        // The shader skips the outer 2% of a map, so the sphere stays inside it.
        Build(centre, radius * 1.03, lightDirection, mapSize, mapSize / 4);

    /// <summary>
    /// Writes the slots of the lights that get a shadow cube, strongest at the camera first and earlier slots first
    /// on a tie, and returns how many.
    /// </summary>
    public static int SelectPointLights(ReadOnlySpan<(Vector3 Position, float Intensity, bool CastsShadows)> lights,
        Vector3 camera, Span<int> slots)
    {
        Span<float> scores = stackalloc float[MaxShadowedPointLights];
        var count = 0;
        for (var i = 0; i < lights.Length; i++)
        {
            var (position, intensity, castsShadows) = lights[i];
            if (!castsShadows || intensity <= 0f)
            {
                continue;
            }

            var score = intensity / MathF.Max(Vector3.DistanceSquared(position, camera), 1f);
            var at = count;
            while (at > 0 && score > scores[at - 1])
            {
                at--;
            }

            if (at == MaxShadowedPointLights)
            {
                continue;
            }

            count = Math.Min(count + 1, MaxShadowedPointLights);
            for (var j = count - 1; j > at; j--)
            {
                scores[j] = scores[j - 1];
                slots[j] = slots[j - 1];
            }

            scores[at] = score;
            slots[at] = i;
        }

        return count;
    }

    /// <summary>Far plane of a light's shadow cube: where the shader stops lighting (intensity / d² below 0.01).</summary>
    public static float PointFarPlane(float intensity) =>
        Math.Clamp(10f * MathF.Sqrt(MathF.Max(intensity, 0f)), 1f, 500f);

    // Centre and squared half diagonal of the frustum's cross-section at a view depth.
    static (double X, double Y, double HalfDiagonalSquared) Slice(in Matrix4x4 projection, double depth)
    {
        var perspective = MathF.Abs(projection.M34) > 0.5f;
        var scale = perspective ? depth : 1;
        double x = perspective ? projection.M31 : -projection.M41;
        double y = perspective ? projection.M32 : -projection.M42;
        var halfWidth = scale / projection.M11;
        var halfHeight = scale / projection.M22;
        return (x * halfWidth, y * halfHeight, halfWidth * halfWidth + halfHeight * halfHeight);
    }

    // The map moves in steps of whole texels, and is wider than the sphere by one step so it stays covered.
    static ShadowCascade Build(Vector3 centre, double radius, Vector3 lightDirection, int mapSize, int stepTexels)
    {
        // The basis depends on the light alone, or the texel grid would turn with the camera.
        var forward = Vector3.Normalize(lightDirection);
        var right = Vector3.Normalize(
            Vector3.Cross(forward, MathF.Abs(forward.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY));
        var up = Vector3.Cross(right, forward);

        var halfSize = radius * mapSize / (mapSize - 1 - stepTexels);
        var texel = 2 * halfSize / mapSize;
        var step = texel * stepTexels;
        var x = Math.Round(Dot(centre, right) / step) * step;
        var y = Math.Round(Dot(centre, up) / step) * step;
        // Along the light the map only moves in quarters of its size, so motion that way leaves it as it is.
        var depthStep = halfSize / 4;
        var z = Math.Round(Dot(centre, forward) / depthStep) * depthStep;
        var depthRange = (float)(2 * halfSize + depthStep) + CasterReach;
        var view = new Matrix4x4(
            right.X, up.X, -forward.X, 0f,
            right.Y, up.Y, -forward.Y, 0f,
            right.Z, up.Z, -forward.Z, 0f,
            (float)-x, (float)-y, (float)(z - halfSize - depthStep / 2 - CasterReach), 1f);
        var half = (float)halfSize;
        var projection = Matrix4x4.CreateOrthographicOffCenter(-half, half, -half, half, 0f, depthRange);
        return new ShadowCascade(view, projection, (float)texel, depthRange);
    }

    static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
}
