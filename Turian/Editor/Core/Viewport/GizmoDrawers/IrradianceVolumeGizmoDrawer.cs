namespace Turian.Editor.Core;

/// <summary>Draws an irradiance volume's box and a cross at each of its probes, thinned out in dense volumes.</summary>
[CustomGizmo(typeof(IrradianceVolumeGizmoDrawer), typeof(IrradianceVolumeComponent))]
public sealed class IrradianceVolumeGizmoDrawer : IGizmoDrawer
{
    /// <summary>The most probe markers drawn for one volume.</summary>
    public const int MaxMarkers = 512;

    const float markerHalfSize = 0.06f;

    static readonly Vector4 color = new(1f, 0.85f, 0.35f, 1f);

    /// <inheritdoc/>
    public void DrawGizmos(Gizmos gizmos, Component component)
    {
        ArgumentNullException.ThrowIfNull(gizmos);
        if (component is not IrradianceVolumeComponent volume || volume.Node is null)
        {
            return;
        }

        gizmos.Color = color;
        gizmos.Thickness = 1.2f;
        var size = volume.WorldSize;
        gizmos.DrawWireCube(volume.Center, size);

        var counts = volume.ProbeCounts;
        var step = size / new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1);
        var stride = 1;
        while (Drawn(counts.X, stride) * Drawn(counts.Y, stride) * Drawn(counts.Z, stride) > MaxMarkers)
        {
            stride++;
        }

        var min = volume.Min;
        for (var x = 0; x < counts.X; x += stride)
        {
            for (var y = 0; y < counts.Y; y += stride)
            {
                for (var z = 0; z < counts.Z; z += stride)
                {
                    var position = min + (step * new Vector3(x, y, z));
                    gizmos.DrawLine(position - (Vector3.UnitX * markerHalfSize), position + (Vector3.UnitX * markerHalfSize));
                    gizmos.DrawLine(position - (Vector3.UnitY * markerHalfSize), position + (Vector3.UnitY * markerHalfSize));
                    gizmos.DrawLine(position - (Vector3.UnitZ * markerHalfSize), position + (Vector3.UnitZ * markerHalfSize));
                }
            }
        }
    }

    static int Drawn(int count, int stride) => (count + stride - 1) / stride;
}
