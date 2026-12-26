namespace Turian.Tests;

/// <summary>Checks the toroidal probe storage and the per-frame capture order of an irradiance volume.</summary>
public sealed class ProbeGridTests
{
    static readonly Vector3Int Counts = new(5, 3, 4);

    // Scrolls without capturing anything and counts the tiles that lost their cell.
    static int Invalidated(ProbeGrid grid, Vector3 camera)
    {
        grid.NextProbes([], camera);
        return grid.TakeInvalidated(new int[grid.Count]);
    }

    /// <summary>Negative cells land where the shader's <c>probeUv</c> reads them.</summary>
    [Fact]
    public void StorageIndexMatchesTheShader()
    {
        var grid = ProbeGrid.Following(Counts, Vector3.One);
        for (var z = -9; z < 9; z++)
        {
            for (var y = -9; y < 9; y++)
            {
                for (var x = -9; x < 9; x++)
                {
                    var sx = (x % 5 + 5) % 5;
                    var sy = (y % 3 + 3) % 3;
                    var sz = (z % 4 + 4) % 4;
                    Assert.Equal(sx + 5 * (sy + 3 * sz), grid.StorageIndex(new Vector3Int(x, y, z)));
                }
            }
        }
    }

    /// <summary>Every requested position belongs to its slot and lies inside the volume.</summary>
    [Fact]
    public void RequestsCarryTheirCellsPosition()
    {
        var grid = ProbeGrid.Following(Counts, new Vector3(2f));
        var requests = new ProbeRequest[grid.Count];
        Assert.Equal(grid.Count, grid.NextProbes(requests, new Vector3(-31f, 7f, -3f)));
        foreach (var request in requests)
        {
            var cell = request.Position / grid.Spacing;
            var whole = new Vector3Int((int)MathF.Round(cell.X), (int)MathF.Round(cell.Y), (int)MathF.Round(cell.Z));
            Assert.Equal(request.Index, grid.StorageIndex(whole));
            Assert.InRange(whole.X - grid.BaseCell.X, 0, 4);
            Assert.InRange(whole.Y - grid.BaseCell.Y, 0, 2);
            Assert.InRange(whole.Z - grid.BaseCell.Z, 0, 3);
        }

        Assert.Equal(grid.Count, requests.Select(static request => request.Index).Distinct().Count());
    }

    /// <summary>Scrolling one cell invalidates one plane, a jump invalidates every probe, jitter nothing.</summary>
    [Fact]
    public void ScrollingInvalidatesOnlyChangedCells()
    {
        var grid = ProbeGrid.Following(Counts, Vector3.One);
        grid.NextProbes(new ProbeRequest[grid.Count], Vector3.Zero);
        var home = grid.BaseCell;

        Assert.Equal(0, Invalidated(grid, new Vector3(0.2f, 0f, 0f)));
        Assert.Equal(3 * 4, Invalidated(grid, new Vector3(1f, 0f, 0f)));
        Assert.Equal(home + Vector3Int.UnitX, grid.BaseCell);
        grid.NextProbes(new ProbeRequest[grid.Count], new Vector3(1f, 0f, 0f));
        Assert.Equal(5 * 4, Invalidated(grid, new Vector3(1f, -1f, 0f)));
        grid.NextProbes(new ProbeRequest[grid.Count], new Vector3(1f, -1f, 0f));
        Assert.Equal(grid.Count, Invalidated(grid, new Vector3(500f, 0f, 0f)));
    }

    /// <summary>A new volume's tiles are all invalid until captured.</summary>
    [Fact]
    public void UncapturedTilesAreReportedOnce()
    {
        var grid = ProbeGrid.Following(Counts, Vector3.One);
        var requests = new ProbeRequest[7];
        grid.NextProbes(requests, Vector3.Zero);
        var slots = new int[grid.Count];
        Assert.Equal(grid.Count - 7, grid.TakeInvalidated(slots));
        Assert.DoesNotContain(requests[0].Index, slots[..(grid.Count - 7)]);
        Assert.Equal(0, grid.TakeInvalidated(slots));
    }

    /// <summary>New probes come nearest first, and budgeted frames then refresh every probe.</summary>
    [Fact]
    public void FillsNearestFirstThenVisitsEveryProbe()
    {
        var grid = ProbeGrid.Fit(Vector3.Zero, new Vector3(4f, 2f, 3f), 1f);
        Assert.Equal(Counts, grid.Counts);
        var camera = new Vector3(0.1f, 0.2f, 0.3f);
        var requests = new ProbeRequest[7];
        var slots = new int[grid.Count];
        var last = 0f;
        var seen = new HashSet<int>();
        while (seen.Count < grid.Count)
        {
            var count = grid.NextProbes(requests, camera);
            foreach (var request in requests[..count].Where(static request => request.Fresh))
            {
                var distance = Vector3.DistanceSquared(request.Position, camera);
                Assert.True(distance >= last);
                last = distance;
                Assert.True(seen.Add(request.Index));
            }

            grid.TakeFading(slots);
        }

        for (var frame = 0; frame < ProbeGrid.FadeFrames; frame++)
        {
            grid.TakeFading(slots);
        }

        var refreshed = new HashSet<int>();
        for (var frame = 0; frame < 9; frame++)
        {
            var count = grid.NextProbes(requests, camera);
            Assert.Equal(7, count);
            Assert.All(requests, static request => Assert.False(request.Fresh));
            refreshed.UnionWith(requests.Select(static request => request.Index));
        }

        Assert.Equal(grid.Count, refreshed.Count);
    }

    /// <summary>A captured probe fades in over the same number of frames, once a frame, and is not captured meanwhile.</summary>
    [Fact]
    public void CapturedProbesFadeInOnce()
    {
        var grid = ProbeGrid.Fit(Vector3.Zero, Vector3.One, 1f);
        var requests = new ProbeRequest[1];
        var slots = new int[grid.Count];
        Assert.Equal(1, grid.NextProbes(requests, Vector3.Zero));
        var slot = requests[0].Index;
        // The capture writes the first step itself.
        Assert.Equal(0, grid.TakeFading(slots));
        for (var frame = 1; frame < ProbeGrid.FadeFrames; frame++)
        {
            Assert.Equal(0, grid.NextProbes([], Vector3.Zero));
            Assert.Equal(1, grid.TakeFading(slots));
            Assert.Equal(slot, slots[0]);
        }

        Assert.Equal(0, grid.TakeFading(slots));
    }

    /// <summary>Probes that scroll away while they fade in start over.</summary>
    [Fact]
    public void ScrollingStopsTheFadeOfLostCells()
    {
        var grid = ProbeGrid.Following(Counts, Vector3.One);
        var slots = new int[grid.Count];
        grid.NextProbes(new ProbeRequest[grid.Count], Vector3.Zero);
        grid.TakeFading(slots);
        Assert.Equal(grid.Count, Invalidated(grid, new Vector3(500f, 0f, 0f)));
        Assert.Equal(0, grid.TakeFading(slots));
        Assert.Equal(grid.Count, grid.Unfilled);
    }

    /// <summary>The probes around the focus are captured before those around the camera.</summary>
    [Fact]
    public void FocusComesFirst()
    {
        var grid = ProbeGrid.Fit(Vector3.Zero, new Vector3(4f, 2f, 3f), 1f);
        var requests = new ProbeRequest[1];
        grid.NextProbes(requests, Vector3.Zero, new Vector3(4f, 2f, 3f));
        Assert.Equal(new Vector3(4f, 2f, 3f), requests[0].Position);
    }

    /// <summary>A huge or flat box still gives a legal grid.</summary>
    [Fact]
    public void FitStaysWithinTheLimits()
    {
        var huge = ProbeGrid.Fit(new Vector3(-1000f), new Vector3(1000f), 0.5f);
        Assert.InRange(huge.Count, 8, ProbeGrid.MaxProbes);
        var flat = ProbeGrid.Fit(Vector3.Zero, new Vector3(10f, 0f, 10f), 2f);
        Assert.Equal(2, flat.Counts.Y);
        Assert.True(flat.Spacing.Y > 0f);
    }

    /// <summary>Steady refreshing and scrolling allocate nothing.</summary>
    [Fact]
    public void DoesNotAllocatePerFrame()
    {
        var grid = ProbeGrid.Following(new Vector3Int(16), Vector3.One);
        var requests = new ProbeRequest[32];
        var slots = new int[grid.Count];
        var camera = Vector3.Zero;
        grid.NextProbes(requests, camera);

        Assert.Equal(0, AllocationProbe.Minimum(() =>
        {
            camera.X += 1f;
            grid.NextProbes(requests, camera);
            grid.TakeInvalidated(slots);
        }));
    }
}
