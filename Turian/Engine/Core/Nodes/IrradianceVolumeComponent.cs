namespace Turian.Engine.Core;

/// <summary>Fills its box with a grid of light probes that give the surfaces inside indirect diffuse light.</summary>
[DisallowMultipleComponent]
[ComponentContextMenu("Rendering/Irradiance Volume")]
[TypeId("c4a1e8d5-6b92-4f3e-8a07-19d2b5c7e643")]
public class IrradianceVolumeComponent : BoxVolumeComponent
{
    /// <summary>The most probes one volume holds.</summary>
    public const int MaxProbes = 4096;

    const float minSpacing = 0.05f;

    /// <summary>Creates a volume sized for a room.</summary>
    public IrradianceVolumeComponent() => Size = new Vector3(16f, 8f, 16f);

    /// <summary>Gets or sets the wanted distance between probes in metres, at least 0.05.</summary>
    public float Spacing
    {
        get;
        set => field = float.IsFinite(value) && value > minSpacing ? value : minSpacing;
    } = 1f;

    /// <summary>Gets or sets the strength of the indirect light.</summary>
    public float Intensity
    {
        get;
        set => field = float.IsFinite(value) && value > 0f ? value : 0f;
    } = 1f;

    /// <summary>
    /// Gets <see cref="Spacing"/>, grown uniformly when the box would otherwise need more than
    /// <see cref="MaxProbes"/> probes.
    /// </summary>
    [JsonIgnore]
    [Hide]
    public float EffectiveSpacing
    {
        get
        {
            var size = WorldSize;

            // No spacing below the cube root can fit, so the search starts there.
            var spacing = Math.Max(Spacing, (float)Math.Cbrt((double)size.X * size.Y * size.Z / MaxProbes));
            while (Total(Counts(size, spacing)) > MaxProbes)
            {
                spacing *= 1.01f;
            }

            return spacing;
        }
    }

    /// <summary>Gets the number of probes along each axis, at least two, spanning the box face to face.</summary>
    [JsonIgnore]
    [Hide]
    public Vector3Int ProbeCounts => Counts(WorldSize, EffectiveSpacing);

    static long Total(Vector3Int counts) => (long)counts.X * counts.Y * counts.Z;

    static Vector3Int Counts(Vector3 size, float spacing) =>
        new(Count(size.X, spacing), Count(size.Y, spacing), Count(size.Z, spacing));

    // The tolerance keeps an exact multiple of the spacing from gaining a probe through rounding; the upper bound
    // keeps a long thin box's intermediate product from overflowing.
    static int Count(float length, float spacing) =>
        (int)Math.Clamp(MathF.Ceiling((length / spacing) - 1e-4f) + 1f, 2f, MaxProbes + 1f);
}
