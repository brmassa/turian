namespace Turian.Engine.Core;

/// <summary>A stretch of clip time that playback travelled, which events and root motion are read from.</summary>
/// <param name="From">The time in seconds it started at, within the clip.</param>
/// <param name="Delta">The clip seconds travelled; negative backwards, and past the clip's end when looping.</param>
/// <param name="IncludesStart">Whether a marker at <paramref name="From"/> counts, as at a clip's start.</param>
[PublicAPI]
public readonly record struct AnimationStep(float From, float Delta, bool IncludesStart = false)
{
    // shortcut: one step covers at most this many loops, so a huge delta loses events and travel; raise it if a
    // clip can be skipped further in a frame.
    internal const int MaxPasses = 16;

    // Cuts the step at the loop points; every part after the first starts a new pass.
    internal int Split(float duration, bool loop, Span<(float From, float To)> passes)
    {
        if (!(duration > 0))
        {
            passes[0] = (0, 0);
            return 1;
        }

        if (!loop)
        {
            passes[0] = (From, Math.Clamp(From + Delta, 0, duration));
            return 1;
        }

        return SplitLoops(duration, passes);
    }

    int SplitLoops(float duration, Span<(float From, float To)> passes)
    {
        var forward = Delta >= 0;
        var time = Math.Clamp(From, 0, duration);
        var room = forward ? duration - time : time;
        var remaining = Capped(MathF.Abs(Delta), room, duration);
        var count = 0;
        while (remaining > room && count < passes.Length - 1)
        {
            passes[count++] = (time, forward ? duration : 0);
            remaining -= room;
            time = forward ? 0 : duration;
            room = duration;
        }

        passes[count++] = (time, Math.Clamp(forward ? time + remaining : time - remaining, 0, duration));
        return count;
    }

    // Drops whole loops past the pass limit, keeping where playback lands.
    static float Capped(float travel, float room, float duration) =>
        travel > room + ((MaxPasses - 1) * duration)
            ? room + ((travel - room) % duration) + ((MaxPasses - 2) * duration)
            : travel;
}
