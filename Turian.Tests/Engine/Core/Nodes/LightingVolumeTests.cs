namespace Turian.Tests;

/// <summary>Tests for the lighting volumes and the environment: weights, precedence, probe grids and persistence.</summary>
public class LightingVolumeTests
{
    static T On<T>(T component, Vector3 position, float scale = 1f) where T : Component
    {
        var node = new Node { Name = "Volume", Transform = new Transform { Position = position, Scale = new(scale) } };
        node.AddComponent(component);
        return component;
    }

    /// <summary>The weight is 0 at the boundary and 1 from the blend distance inwards, following position and scale.</summary>
    [Theory]
    [InlineData(20f, 0f)]
    [InlineData(19f, 0.5f)]
    [InlineData(18f, 1f)]
    [InlineData(10f, 1f)]
    [InlineData(25f, 0f)]
    public void WeightAt_RisesFromTheBoundary(float x, float expected)
    {
        var probe = On(new ReflectionProbeComponent { BlendDistance = 2f }, new(10f, 0f, 0f), scale: 2f);

        Assert.Equal(new Vector3(0f, -10f, -10f), probe.Min);
        Assert.Equal(new Vector3(20f, 10f, 10f), probe.Max);
        Assert.Equal(expected, probe.WeightAt(new(x, 0f, 0f)), 1e-4f);
    }

    /// <summary>With no blend distance the box is all or nothing.</summary>
    [Fact]
    public void WeightAt_WithoutBlendDistanceIsBinary()
    {
        var probe = On(new ReflectionProbeComponent { BlendDistance = 0f }, Vector3.Zero);

        Assert.Equal(1f, probe.WeightAt(new(5f, 0f, 0f)), 1e-6f);
        Assert.Equal(0f, probe.WeightAt(new(5.1f, 0f, 0f)), 1e-6f);
    }

    /// <summary>Priority wins, then the smaller box, then the incoming order.</summary>
    [Fact]
    public void SortByPrecedence_IsPriorityThenSizeThenStable()
    {
        var large = On(new ReflectionProbeComponent { Size = new(20f) }, Vector3.Zero);
        var first = On(new ReflectionProbeComponent { Size = new(5f) }, Vector3.Zero);
        var second = On(new ReflectionProbeComponent { Size = new(5f) }, Vector3.Zero);
        var important = On(new ReflectionProbeComponent { Size = new(50f), Priority = 1 }, Vector3.Zero);
        List<ReflectionProbeComponent> volumes = [large, first, second, important];

        BoxVolumeComponent.SortByPrecedence(volumes);

        Assert.Equal([important, first, second, large], volumes);
    }

    /// <summary>A small box spaces probes as asked, with at least two along every axis.</summary>
    [Fact]
    public void ProbeCounts_SpanTheBox()
    {
        var volume = On(new IrradianceVolumeComponent(), Vector3.Zero);

        Assert.Equal(new Vector3Int(17, 9, 17), volume.ProbeCounts);
        Assert.Equal(1f, volume.EffectiveSpacing, 1e-6f);

        volume.Size = new(0f, 0.5f, 3f);
        Assert.Equal(new Vector3Int(2, 2, 4), volume.ProbeCounts);
    }

    /// <summary>A box needing too many probes spaces them further apart until they fit.</summary>
    [Theory]
    [InlineData(100f, 100f, 100f)]
    [InlineData(100000f, 1f, 1f)]
    public void ProbeCounts_NeverExceedTheLimit(float x, float y, float z)
    {
        var volume = On(new IrradianceVolumeComponent { Size = new(x, y, z), Spacing = 0f }, Vector3.Zero);

        var counts = volume.ProbeCounts;

        Assert.True((long)counts.X * counts.Y * counts.Z <= IrradianceVolumeComponent.MaxProbes);
        Assert.True(counts.X >= 2 && counts.Y >= 2 && counts.Z >= 2);
        Assert.True(volume.EffectiveSpacing > volume.Spacing);
    }

    /// <summary>Out-of-range and non-finite values are pulled into range.</summary>
    [Fact]
    public void Setters_RejectNonsense()
    {
        var volume = new IrradianceVolumeComponent
        {
            Size = new(-1f, float.NaN, 2f),
            BlendDistance = -3f,
            Intensity = float.NaN,
            Spacing = float.NaN,
        };

        Assert.Equal(new Vector3(0f, 0f, 2f), volume.Size);
        Assert.Equal(0f, volume.BlendDistance, 1e-6f);
        Assert.Equal(0f, volume.Intensity, 1e-6f);
        Assert.Equal(0.05f, volume.Spacing, 1e-6f);
    }

    /// <summary>Every setting survives saving a scene, while the capture counter does not.</summary>
    [Fact]
    public void Components_RoundTripThroughSerialization()
    {
        var node = new Node { Name = "Lighting" };
        var probe = new ReflectionProbeComponent
        {
            Size = new(1f, 2f, 3f),
            BlendDistance = 0.5f,
            Priority = 4,
            Intensity = 2f,
            UpdateMode = ProbeUpdateMode.Realtime,
        };
        probe.Refresh();
        node.AddComponent(probe);
        node.AddComponent(new IrradianceVolumeComponent { Spacing = 2f, Intensity = 3f });
        var texture = Guid.NewGuid();
        node.AddComponent(new EnvironmentComponent
        {
            Source = EnvironmentSource.Texture,
            Texture = new() { AssetId = texture },
            SkyColor = new(1f, 2f, 3f, 1f),
            Rotation = 90f,
            ShowBackground = false,
        });

        var json = Serializer.Serialize(node);
        var loaded = Serializer.LoadData<Node>(json)!;

        var loadedProbe = loaded.GetComponent<ReflectionProbeComponent>()!;
        Assert.Equal(new Vector3(1f, 2f, 3f), loadedProbe.Size);
        Assert.Equal(0.5f, loadedProbe.BlendDistance, 1e-6f);
        Assert.Equal(4, loadedProbe.Priority);
        Assert.Equal(2f, loadedProbe.Intensity, 1e-6f);
        Assert.Equal(ProbeUpdateMode.Realtime, loadedProbe.UpdateMode);
        Assert.Equal(0, loadedProbe.CaptureVersion);
        var volume = loaded.GetComponent<IrradianceVolumeComponent>()!;
        Assert.Equal(2f, volume.Spacing, 1e-6f);
        Assert.Equal(3f, volume.Intensity, 1e-6f);
        Assert.Equal(new Vector3(16f, 8f, 16f), volume.Size);
        var environment = loaded.GetComponent<EnvironmentComponent>()!;
        Assert.Equal(EnvironmentSource.Texture, environment.Source);
        Assert.Equal(texture, environment.Texture!.AssetId);
        Assert.Equal(new Vector4(1f, 2f, 3f, 1f), environment.SkyColor);
        Assert.Equal(90f, environment.Rotation, 1e-6f);
        Assert.False(environment.ShowBackground);
        Assert.DoesNotContain("ProbeCounts", json, StringComparison.Ordinal);
        Assert.DoesNotContain("CaptureVersion", json, StringComparison.Ordinal);
    }
}
