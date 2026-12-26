namespace Turian.Tests;

/// <summary>Tests for the gizmos of the reflection probe, the irradiance volume and the environment.</summary>
public class LightingGizmoDrawerTests
{
    static Gizmos Draw(IGizmoDrawer drawer, Component component)
    {
        new Node { Name = "Node" }.AddComponent(component);
        var gizmos = new Gizmos();
        drawer.DrawGizmos(gizmos, component);
        return gizmos;
    }

    /// <summary>A probe draws its box and the capture point.</summary>
    [Fact]
    public void ReflectionProbe_DrawsItsBox()
    {
        var gizmos = Draw(new ReflectionProbeGizmoDrawer(), new ReflectionProbeComponent());

        Assert.Contains(gizmos.WorldLines, static line => line.A == new Vector3(-5f, -5f, -5f));
    }

    /// <summary>A volume draws 12 box edges and three lines per probe.</summary>
    [Fact]
    public void IrradianceVolume_MarksEveryProbe()
    {
        var gizmos = Draw(new IrradianceVolumeGizmoDrawer(), new IrradianceVolumeComponent { Size = new(2f) });

        Assert.Equal(12 + (27 * 3), gizmos.LineCount);
    }

    /// <summary>A dense volume draws a thinned set of markers.</summary>
    [Fact]
    public void IrradianceVolume_CapsItsMarkers()
    {
        var gizmos = Draw(new IrradianceVolumeGizmoDrawer(), new IrradianceVolumeComponent { Size = new(100f) });

        Assert.InRange(gizmos.LineCount, 13, 12 + (IrradianceVolumeGizmoDrawer.MaxMarkers * 3));
    }

    /// <summary>An environment draws a marker, and a component of another type draws nothing.</summary>
    [Fact]
    public void Environment_DrawsAMarker()
    {
        Assert.NotEqual(0, Draw(new EnvironmentGizmoDrawer(), new EnvironmentComponent()).LineCount);
        Assert.Equal(0, Draw(new EnvironmentGizmoDrawer(), new LightComponent()).LineCount);
    }
}
