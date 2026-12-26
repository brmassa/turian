namespace Turian.Editor.Core;

/// <summary>Marks an environment's node with a small globe in the horizon color; the sky itself has no position.</summary>
[CustomGizmo(typeof(EnvironmentGizmoDrawer), typeof(EnvironmentComponent))]
public sealed class EnvironmentGizmoDrawer : IGizmoDrawer
{
    /// <inheritdoc/>
    public void DrawGizmos(Gizmos gizmos, Component component)
    {
        ArgumentNullException.ThrowIfNull(gizmos);
        if (component is not EnvironmentComponent environment || environment.Node is null)
        {
            return;
        }

        var tint = environment.HorizonColor;
        gizmos.Color = new Vector4(tint.X, tint.Y, tint.Z, 1f);
        gizmos.Thickness = 1.5f;
        gizmos.DrawWireSphere(environment.Node.GlobalTransform.Position, 0.4f);
    }
}
