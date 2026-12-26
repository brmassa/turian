namespace Turian.Engine.Core;

/// <summary>
/// An axis-aligned box of influence centred on the node, shared by every volume type. It uses the node's position and
/// scale only: rotation is ignored.
/// </summary>
public abstract class BoxVolumeComponent : Component
{
    const float maxExtent = 100_000f;

    /// <summary>Gets or sets the box size in metres before the node's scale, each axis from 0 to 100000.</summary>
    public Vector3 Size
    {
        get;
        set => field = Vector3.Clamp(
            new Vector3(Finite(value.X), Finite(value.Y), Finite(value.Z)), Vector3.Zero, new Vector3(maxExtent));
    } = new(10f);

    /// <summary>Gets or sets the distance inwards from the faces over which the influence rises to full.</summary>
    public float BlendDistance
    {
        get;
        set => field = Finite(value);
    } = 1f;

    /// <summary>Gets or sets which volume wins where several overlap; higher wins.</summary>
    public int Priority { get; set; }

    /// <summary>Gets the lowest world-space corner of the box.</summary>
    [JsonIgnore]
    [Hide]
    public Vector3 Min => Center - (WorldSize * 0.5f);

    /// <summary>Gets the highest world-space corner of the box.</summary>
    [JsonIgnore]
    [Hide]
    public Vector3 Max => Center + (WorldSize * 0.5f);

    /// <summary>Gets the centre of the box in world space.</summary>
    [JsonIgnore]
    [Hide]
    public Vector3 Center => Node?.GlobalTransform.Position ?? Vector3.Zero;

    /// <summary>Gets the size of the box in world space, with the node's scale applied.</summary>
    [JsonIgnore]
    [Hide]
    public Vector3 WorldSize => Vector3.Abs(Size * (Node?.GlobalTransform.Scale ?? Vector3.One));

    /// <summary>
    /// The influence at <paramref name="point"/>: 0 on and outside the boundary, 1 from
    /// <see cref="BlendDistance"/> inwards. With no blend distance the whole box, faces included, is 1.
    /// </summary>
    /// <param name="point">A world-space position.</param>
    public float WeightAt(Vector3 point)
    {
        var inside = (WorldSize * 0.5f) - Vector3.Abs(point - Center);
        var depth = MathF.Min(inside.X, MathF.Min(inside.Y, inside.Z));
        if (BlendDistance <= 0f)
        {
            return depth >= 0f ? 1f : 0f;
        }

        return Math.Clamp(depth / BlendDistance, 0f, 1f);
    }

    /// <summary>
    /// Orders volumes by priority descending, then smaller box first, keeping the incoming order on ties. It sorts in
    /// place without allocating.
    /// </summary>
    /// <param name="volumes">The volumes to order.</param>
    public static void SortByPrecedence<T>(List<T> volumes) where T : BoxVolumeComponent
    {
        ArgumentNullException.ThrowIfNull(volumes);

        // Insertion sort: stable, allocation free, and a scene holds few volumes.
        for (var i = 1; i < volumes.Count; i++)
        {
            var volume = volumes[i];
            var j = i - 1;
            while (j >= 0 && Precedes(volume, volumes[j]))
            {
                volumes[j + 1] = volumes[j];
                j--;
            }

            volumes[j + 1] = volume;
        }
    }

    static bool Precedes(BoxVolumeComponent left, BoxVolumeComponent right) =>
        left.Priority != right.Priority ? left.Priority > right.Priority : left.Volume < right.Volume;

    float Volume
    {
        get
        {
            var size = WorldSize;
            return size.X * size.Y * size.Z;
        }
    }

    static float Finite(float value) => float.IsFinite(value) && value > 0f ? value : 0f;
}
