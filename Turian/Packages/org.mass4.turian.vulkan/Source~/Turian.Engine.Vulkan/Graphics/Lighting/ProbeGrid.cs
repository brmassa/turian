namespace Turian.Engine.Core;

/// <summary>A probe to capture this frame.</summary>
/// <param name="Index">Storage index in the volume's atlas layer.</param>
/// <param name="Position">World position to capture from.</param>
/// <param name="Fresh">The atlas holds nothing usable for it, so it must be written without hysteresis.</param>
readonly record struct ProbeRequest(int Index, Vector3 Position, bool Fresh);

/// <summary>
/// The logical state of one irradiance volume: which grid cell every atlas slot holds and which probes to capture next.
/// A cell is stored at cell modulo counts, as <c>probeUv</c> in lighting.slang reads it, so scrolling keeps the rest.
/// </summary>
sealed class ProbeGrid
{
    /// <summary>The most probes one volume holds.</summary>
    public const int MaxProbes = 4096;

    // A following volume moves once the camera is this many cells off centre, so it cannot flicker between two cells.
    const float ScrollThreshold = 0.75f;
    const float MinimumSpacing = 0.01f;
    const float MaximumCell = 1e9f;

    /// <summary>Frames a captured probe takes to replace what was shown before it, as probeIrradiance.slang steps it.</summary>
    public const int FadeFrames = 16;

    readonly bool follows;
    readonly Vector3 anchor;
    readonly bool[] filled;
    readonly bool[] stale;
    readonly byte[] fades;
    readonly int[] nearest;
    readonly float[] nearestDistances;
    int unfilled;
    int fading;
    int cursor;

    ProbeGrid(Vector3Int counts, Vector3 spacing, Vector3 anchor, bool follows)
    {
        if (counts.X < 2 || counts.Y < 2 || counts.Z < 2 || (long)counts.X * counts.Y * counts.Z > MaxProbes)
        {
            throw new ArgumentOutOfRangeException(nameof(counts), counts, "Each axis needs 2 or more probes.");
        }

        Counts = counts;
        Spacing = Vector3.Max(spacing, new Vector3(MinimumSpacing));
        this.anchor = anchor;
        this.follows = follows;
        Count = counts.X * counts.Y * counts.Z;
        filled = new bool[Count];
        stale = new bool[Count];
        fades = new byte[Count];
        Array.Fill(stale, true);
        nearest = new int[Count];
        nearestDistances = new float[Count];
        unfilled = Count;
    }

    /// <summary>Probes per axis.</summary>
    public Vector3Int Counts { get; }

    /// <summary>Distance between neighbouring probes, per axis.</summary>
    public Vector3 Spacing { get; }

    /// <summary>Number of probes.</summary>
    public int Count { get; }

    /// <summary>Probes that were never captured, or whose cell changed since.</summary>
    public int Unfilled => unfilled;

    /// <summary>Grid cell of the first probe.</summary>
    public Vector3Int BaseCell { get; private set; }

    /// <summary>World position of the first probe.</summary>
    public Vector3 Origin => anchor + (Vector3)BaseCell * Spacing;

    /// <summary>A volume filling an authored box; the spacing widens when the box would need too many probes.</summary>
    public static ProbeGrid Fit(Vector3 boxMin, Vector3 boxMax, float spacing)
    {
        var size = Vector3.Max(boxMax - boxMin, new Vector3(MinimumSpacing));
        var step = float.IsFinite(spacing) ? Math.Max(spacing, MinimumSpacing) : 1f;
        Vector3Int counts;
        while (true)
        {
            counts = new Vector3Int(Probes(size.X, step), Probes(size.Y, step), Probes(size.Z, step));
            if ((long)counts.X * counts.Y * counts.Z <= MaxProbes)
            {
                break;
            }

            step *= 1.1f;
        }

        return new ProbeGrid(counts, size / (Vector3)(counts - Vector3Int.One), boxMin, false);

        static int Probes(float length, float step) =>
            (int)Math.Clamp(MathF.Ceiling(length / step - 1e-3f) + 1f, 2f, MaxProbes);
    }

    /// <summary>A volume that stays centred on the camera, scrolling by whole cells.</summary>
    public static ProbeGrid Following(Vector3Int counts, Vector3 spacing) => new(counts, spacing, Vector3.Zero, true);

    /// <summary>The atlas slot of a grid cell.</summary>
    public int StorageIndex(Vector3Int cell) =>
        Wrap(cell.X, Counts.X) + Counts.X * (Wrap(cell.Y, Counts.Y) + Counts.Y * Wrap(cell.Z, Counts.Z));

    /// <summary>
    /// Scrolls to the camera and writes up to <paramref name="requests"/> probes to capture: never-filled ones first,
    /// nearest to <paramref name="focus"/> first, then the others in turn. The returned probes count as filled.
    /// </summary>
    /// <param name="requests">Receives the probes; its length is the budget.</param>
    /// <param name="cameraPosition">What a following volume stays centred on.</param>
    /// <param name="focus">The point that matters most, or null for the camera.</param>
    public int NextProbes(Span<ProbeRequest> requests, Vector3 cameraPosition, Vector3? focus = null)
    {
        if (!float.IsFinite(cameraPosition.LengthSquared()))
        {
            cameraPosition = Origin;
        }

        Scroll(cameraPosition);

        var fresh = SelectNearestUnfilled(Math.Min(requests.Length, unfilled), focus ?? cameraPosition);
        for (var i = 0; i < fresh; i++)
        {
            requests[i] = new ProbeRequest(nearest[i], Position(nearest[i]), true);
        }

        var total = fresh;
        for (var step = 0; step < Count && total < requests.Length; step++)
        {
            var slot = cursor;
            cursor = (cursor + 1) % Count;
            // One frame must not write a tile twice, and a fading one is written each frame.
            if (filled[slot] && fades[slot] == 0)
            {
                requests[total++] = new ProbeRequest(slot, Position(slot), false);
            }
        }

        for (var i = 0; i < fresh; i++)
        {
            filled[nearest[i]] = true;
            stale[nearest[i]] = false;
            fades[nearest[i]] = FadeFrames;
        }

        unfilled -= fresh;
        fading += fresh;
        return total;
    }

    /// <summary>
    /// Writes the slots whose atlas tile holds another cell's light and must be marked invalid, each reported once.
    /// Call after <see cref="NextProbes"/>, so a slot captured this frame is not also cleared.
    /// </summary>
    public int TakeInvalidated(Span<int> slots)
    {
        var total = 0;
        for (var slot = 0; slot < Count && total < slots.Length; slot++)
        {
            if (stale[slot])
            {
                stale[slot] = false;
                slots[total++] = slot;
            }
        }

        return total;
    }

    /// <summary>
    /// Writes the slots captured in earlier frames that are still fading in and takes one step off each. Call after
    /// <see cref="NextProbes"/>.
    /// </summary>
    public int TakeFading(Span<int> slots)
    {
        var total = 0;
        for (var slot = 0; fading > 0 && slot < Count; slot++)
        {
            if (fades[slot] == 0)
            {
                continue;
            }

            // The capture itself took the first step.
            if (fades[slot]-- < FadeFrames)
            {
                slots[total++] = slot;
            }

            if (fades[slot] == 0)
            {
                fading--;
            }
        }

        return total;
    }

    static int Wrap(int value, int count) => (value % count + count) % count;

    Vector3Int Cell(int slot, Vector3Int first) => new(
        first.X + Wrap(slot % Counts.X - first.X, Counts.X),
        first.Y + Wrap(slot / Counts.X % Counts.Y - first.Y, Counts.Y),
        first.Z + Wrap(slot / (Counts.X * Counts.Y) - first.Z, Counts.Z));

    Vector3 Position(int slot) => anchor + (Vector3)Cell(slot, BaseCell) * Spacing;

    void Scroll(Vector3 cameraPosition)
    {
        if (!follows)
        {
            return;
        }

        var ideal = cameraPosition / Spacing - (Vector3)(Counts - Vector3Int.One) * 0.5f;
        var next = new Vector3Int(
            Step(ideal.X, BaseCell.X), Step(ideal.Y, BaseCell.Y), Step(ideal.Z, BaseCell.Z));
        if (next == BaseCell)
        {
            return;
        }

        for (var slot = 0; slot < Count; slot++)
        {
            if (Cell(slot, BaseCell) == Cell(slot, next))
            {
                continue;
            }

            if (filled[slot])
            {
                filled[slot] = false;
                unfilled++;
                if (fades[slot] > 0)
                {
                    fades[slot] = 0;
                    fading--;
                }
            }

            stale[slot] = true;
        }

        BaseCell = next;

        static int Step(float ideal, int current) => MathF.Abs(ideal - current) > ScrollThreshold
            ? (int)MathF.Round(Math.Clamp(ideal, -MaximumCell, MaximumCell))
            : current;
    }

    int SelectNearestUnfilled(int wanted, Vector3 cameraPosition)
    {
        var found = 0;
        for (var slot = 0; wanted > 0 && slot < Count; slot++)
        {
            if (filled[slot])
            {
                continue;
            }

            var distance = Vector3.DistanceSquared(Position(slot), cameraPosition);
            if (found == wanted && distance >= nearestDistances[found - 1])
            {
                continue;
            }

            var at = found < wanted ? found++ : wanted - 1;
            for (; at > 0 && nearestDistances[at - 1] > distance; at--)
            {
                nearest[at] = nearest[at - 1];
                nearestDistances[at] = nearestDistances[at - 1];
            }

            nearest[at] = slot;
            nearestDistances[at] = distance;
        }

        return found;
    }
}
