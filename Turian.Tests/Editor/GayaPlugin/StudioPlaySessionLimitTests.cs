namespace Turian.Tests;

/// <summary>The limits on what the Studio holds for, and sends to, a Play worker.</summary>
public sealed class StudioPlaySessionLimitTests
{
    static StudioPlayProcessSession Session() => new(null, NullLogger<StudioPlayProcessSession>.Instance);

    /// <summary>An edit larger than a control message is dropped, and the request still answers.</summary>
    [Fact]
    public async Task OversizedEditIsNotSent()
    {
        await using var session = Session();
        var patch = new JsonObject { ["big"] = new string('a', PlayWorkerProtocol.MaximumControlLength) };

        Assert.Null(await session.SyncRuntimeAsync(patch));
        Assert.Null(await session.SyncRuntimeAsync(patch));
    }

    /// <summary>Only the newest clipboard writes of the game are kept, and none reach an inactive session.</summary>
    [Fact]
    public async Task ClipboardWritesAreBounded()
    {
        await using var session = Session();
        var queue = typeof(StudioPlayProcessSession).GetMethod("QueueClipboard",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (var i = 0; i < 20; i++)
        {
            queue.Invoke(session, [$"{i}"]);
        }

        var held = (Queue<string>)typeof(StudioPlayProcessSession)
            .GetField("clipboardWrites", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        Assert.Equal(16, held.Count);
        Assert.Equal("4", held.Peek());

        List<string> written = [];
        session.ApplyClipboardWrites(written.Add, inputCaptured: true);
        Assert.Empty(written);
        Assert.Empty(held);
    }
}
