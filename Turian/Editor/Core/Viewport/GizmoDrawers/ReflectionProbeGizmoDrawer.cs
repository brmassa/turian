namespace Turian.Editor.Core;

/// <summary>Draws a reflection probe's box of influence and a sphere at its capture point.</summary>
[CustomGizmo(typeof(ReflectionProbeGizmoDrawer), typeof(ReflectionProbeComponent))]
public sealed class ReflectionProbeGizmoDrawer : IGizmoDrawer
{
    static readonly Vector4 color = new(0.4f, 0.9f, 1f, 1f);

    /// <inheritdoc/>
    public void DrawGizmos(Gizmos gizmos, Component component)
    {
        ArgumentNullException.ThrowIfNull(gizmos);
        if (component is not ReflectionProbeComponent probe || probe.Node is null)
        {
            return;
        }

        gizmos.Color = color;
        gizmos.Thickness = 1.2f;
        gizmos.DrawWireCube(probe.Center, probe.WorldSize);
        gizmos.DrawWireSphere(probe.Center, 0.25f);
    }
}
