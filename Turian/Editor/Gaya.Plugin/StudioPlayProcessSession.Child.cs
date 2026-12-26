using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

// Ending a child session, and what its console says.
public sealed partial class StudioPlayProcessSession
{
    // Sends "stop" and lets the writer drain, without failing on a child that is already gone.
    async Task AskChildToStopAsync()
    {
        try
        {
            await SendAsync("stop").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            studio.LogDebug(ex, "Play child stop message could not be sent");
        }

        controls?.Writer.TryComplete();
        lock (gate)
        {
            clipboardWrites.Clear();
        }

        await DrainWriterAsync().ConfigureAwait(false);
    }

    async Task DrainWriterAsync()
    {
        if (writerTask is not null)
        {
            try { await writerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
            {
                studio.LogDebug(ex, "Play worker control writer did not drain before stop");
            }
        }
    }

    // Waits briefly for the child to leave, then ends the reader and releases the transport.
    async Task CloseAsync(PlayProcessSupervisor child)
    {
        try
        {
            await child.Completion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        lifetime?.Cancel();
        await EndReaderAsync().ConfigureAwait(false);
        await DisposePipeAsync().ConfigureAwait(false);
        await child.DisposeAsync().ConfigureAwait(false);
        lifetime?.Dispose();
        lifetime = null;
    }

    async Task EndReaderAsync()
    {
        if (reader is not null)
        {
            try
            {
                await reader.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    async ValueTask DisposePipeAsync()
    {
        if (pipe is not null)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
        pipe = null;
        lifetime?.Dispose();
        lifetime = null;
    }

    void DeleteSnapshot()
    {
        if (Interlocked.Exchange(ref snapshotPath, null) is { } path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                studio.LogWarning(ex, "Could not delete Play scene snapshot {Path}", path);
            }
        }
        try
        {
            Interlocked.Exchange(ref projectInput, null)?.Dispose();
        }
        catch (IOException ex)
        {
            studio.LogWarning(ex, "Could not delete Play project input snapshot");
        }
    }

    ValueTask OnOutput(PlayProcessOutput output)
    {
        if (output.Stream == PlayProcessStream.StandardError)
        {
            lock (gate)
            {
                if (stderrHead.Count < StderrHeadLength)
                {
                    stderrHead.Add(output.Line);
                }
                else
                {
                    stderrTail.Enqueue(output.Line);
                    if (stderrTail.Count > StderrTailLength)
                    {
                        stderrTail.Dequeue();
                    }
                }
            }
        }
        // Output from a standby worker is only diagnostic: its startup text must not read as a Play log.
        var text = ChildMessage(output.Line);
        var target = IsEngineLine(text) ? studio : logger;
        target.Log(playing ? ChildLogLevel(output) : LogLevel.Debug, "{Line}", text);
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes the child logger's level prefix, since the mapped level already carries it.</summary>
    internal static string ChildMessage(string line)
    {
        var prefix = ChildLevelPrefixes.FirstOrDefault(candidate =>
            line.StartsWith(candidate, StringComparison.Ordinal));
        return prefix is null ? line : line[prefix.Length..];
    }

    /// <summary>
    /// Whether a child line names an engine category, such as <c>Turian[0]</c>: that is Studio output, not project output.
    /// </summary>
    internal static bool IsEngineLine(string text)
    {
        var match = ChildCategory.Match(text);
        return match.Success && LogOrigin.IsInternal(match.Groups["category"].Value);
    }

    /// <summary>Maps the console level prefix the child's logger writes to a log level, else falls back to its stream.</summary>
    internal static LogLevel ChildLogLevel(PlayProcessOutput output)
    {
        var line = output.Line;
        return line switch
        {
            _ when line.StartsWith("crit:", StringComparison.Ordinal) => LogLevel.Critical,
            _ when line.StartsWith("fail:", StringComparison.Ordinal) => LogLevel.Error,
            _ when line.StartsWith("warn:", StringComparison.Ordinal) => LogLevel.Warning,
            _ when line.StartsWith("info:", StringComparison.Ordinal) => LogLevel.Information,
            _ when line.StartsWith("dbug:", StringComparison.Ordinal) => LogLevel.Debug,
            _ when line.StartsWith("trce:", StringComparison.Ordinal) => LogLevel.Trace,
            _ => output.Stream == PlayProcessStream.StandardError ? LogLevel.Error : LogLevel.Information,
        };
    }
}
