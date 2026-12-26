namespace Turian.Engine.Core;

/// <summary>One bounded set of timestamp queries for an offscreen target's single in-flight submission.</summary>
sealed unsafe class GpuTimestampQueries(Vk vk, Device device) : IDisposable
{
    /// <summary>The most named phases one submission can report; later marks are ignored.</summary>
    public const int MaxPhases = 16;

    const int queryCount = MaxPhases + 1;
    readonly string[] names = new string[MaxPhases];
    readonly GpuPassTiming[] passes = new GpuPassTiming[MaxPhases];
    QueryPool pool;
    uint validBits;
    double period;
    bool initialized;
    GpuSubmissionStatus failure;
    int written;
    int count;

    /// <summary>The phases of the last completed read, in submission order; reused by the next one.</summary>
    public ReadOnlySpan<GpuPassTiming> Passes => passes.AsSpan(0, count);

    /// <summary>Resets the query range once the previous submission no longer uses it.</summary>
    public void Begin(CommandBuffer commandBuffer)
    {
        if (!initialized)
        {
            Initialize();
        }
        written = count = 0;
        if (pool.Handle != 0)
        {
            vk.CmdResetQueryPool(commandBuffer, pool, 0, queryCount);
            Write(commandBuffer);
        }
    }

    /// <summary>Ends a named phase: the work recorded since the previous mark belongs to it.</summary>
    public void Mark(CommandBuffer commandBuffer, string phase)
    {
        if (pool.Handle == 0 || written is 0 or >= queryCount)
        {
            return;
        }
        names[written - 1] = phase;
        Write(commandBuffer);
    }

    void Write(CommandBuffer commandBuffer)
    {
        vk.CmdWriteTimestamp2(commandBuffer, PipelineStageFlags2.AllCommandsBit, pool, (uint)written);
        written++;
    }

    /// <summary>Reads a completed submission into <see cref="Passes"/> without waiting for availability.</summary>
    public GpuSubmissionStatus Read(TimeSpan submissionEnvelope)
    {
        count = 0;
        if (pool.Handle == 0)
        {
            return failure;
        }
        if (written < 2)
        {
            return GpuSubmissionStatus.Unavailable;
        }
        var timestamps = stackalloc ulong[queryCount];
        var result = vk.GetQueryPoolResults(device.VkDevice, pool, 0, (uint)written, (nuint)(written * sizeof(ulong)),
            timestamps, sizeof(ulong), QueryResultFlags.Result64Bit);
        if (result != Result.Success || !TryDecode(new ReadOnlySpan<ulong>(timestamps, written),
            names.AsSpan(0, written - 1), validBits, period, submissionEnvelope, passes))
        {
            return GpuSubmissionStatus.Unavailable;
        }
        count = written - 1;
        return GpuSubmissionStatus.Complete;
    }

    /// <summary>
    /// Converts wrapping device ticks into elapsed times within one submission: one timestamp starts it and one ends
    /// each named phase. <paramref name="passes"/> is written only on success.
    /// </summary>
    internal static bool TryDecode(ReadOnlySpan<ulong> timestamps, ReadOnlySpan<string> names, uint validBits,
        double period, TimeSpan submissionEnvelope, Span<GpuPassTiming> passes)
    {
        if (timestamps.Length is < 2 or > queryCount || names.Length != timestamps.Length - 1 ||
            passes.Length < names.Length || validBits is 0 or > 64 || !double.IsFinite(period) || period <= 0 ||
            submissionEnvelope < TimeSpan.Zero ||
            submissionEnvelope.TotalNanoseconds >= Math.ScaleB(period, (int)validBits))
        {
            return false;
        }

        var mask = ulong.MaxValue >> (64 - (int)validBits);
        Span<double> durations = stackalloc double[MaxPhases];
        var totalNanoseconds = 0d;
        for (var i = 0; i < names.Length; i++)
        {
            var ticks = unchecked(timestamps[i + 1] - timestamps[i]) & mask;
            durations[i] = ticks * period;
            totalNanoseconds += durations[i];
        }
        // A period of device timestamp rounding and one TimeSpan tick may straddle the host bounds.
        if (!double.IsFinite(totalNanoseconds) || totalNanoseconds > submissionEnvelope.TotalNanoseconds + period + 100)
        {
            return false;
        }

        var offset = 0d;
        for (var i = 0; i < names.Length; i++)
        {
            passes[i] = new GpuPassTiming(names[i], offset, durations[i] / 1_000_000d);
            offset += passes[i].DurationMilliseconds;
        }
        return true;
    }

    void Initialize()
    {
        initialized = true;
        failure = GpuSubmissionStatus.TimestampUnsupported;
        period = device.GetProperties().Limits.TimestampPeriod;
        var families = QueueFamilies();
        if (!TryGetTimestampValidBits(families, out validBits))
        {
            return;
        }
        CreatePool();
    }

    QueueFamilyProperties[] QueueFamilies()
    {
        uint count = 0;
        vk.GetPhysicalDeviceQueueFamilyProperties(device.VkPhysicalDevice, ref count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* pointer = families)
        {
            vk.GetPhysicalDeviceQueueFamilyProperties(device.VkPhysicalDevice, ref count, pointer);
        }
        return families;
    }

    bool TryGetTimestampValidBits(QueueFamilyProperties[] families, out uint bits)
    {
        bits = 0;
        var family = device.GraphicsQueueFamilyIndex;
        if (!ValidPeriod() || family >= families.Length)
        {
            return false;
        }
        bits = families[family].TimestampValidBits;
        return ValidBits(bits);
    }

    bool ValidPeriod() => double.IsFinite(period) && period > 0;

    static bool ValidBits(uint bits) => bits is > 0 and <= 64;

    void CreatePool()
    {
        QueryPoolCreateInfo info = new()
        {
            SType = StructureType.QueryPoolCreateInfo,
            QueryType = QueryType.Timestamp,
            QueryCount = queryCount
        };
        if (vk.CreateQueryPool(device.VkDevice, in info, null, out var created) == Result.Success)
        {
            pool = created;
        }
        failure = GpuSubmissionStatus.Unavailable;
    }

    /// <summary>Releases the query pool after the caller has drained this target's submissions.</summary>
    public void Dispose()
    {
        if (pool.Handle != 0)
        {
            vk.DestroyQueryPool(device.VkDevice, pool, null);
            pool = default;
        }
    }
}
