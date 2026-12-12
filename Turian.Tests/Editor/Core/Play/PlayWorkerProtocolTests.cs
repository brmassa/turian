namespace Turian.Tests;

/// <summary>Checks the local Play worker framing independently of Vulkan and project compilation.</summary>
public sealed class PlayWorkerProtocolTests
{
    /// <summary>Consecutive control messages preserve their boundaries.</summary>
    [Fact]
    public async Task ControlMessagesRoundTrip()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream();
        var first = "{\"kind\":\"pause\"}"u8.ToArray();
        var second = "{\"kind\":\"step\"}"u8.ToArray();
        await PlayWorkerProtocol.WriteControlAsync(stream, first, cancellation);
        await PlayWorkerProtocol.WriteControlAsync(stream, second, cancellation);

        stream.Position = 0;
        Assert.Equal(first, await PlayWorkerProtocol.ReadControlAsync(stream, cancellation));
        Assert.Equal(second, await PlayWorkerProtocol.ReadControlAsync(stream, cancellation));
    }

    /// <summary>An invalid length is rejected before the receiver reads a payload.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(PlayWorkerProtocol.MaximumControlLength + 1)]
    public async Task RejectsInvalidControlLength(int length)
    {
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        using var stream = new MemoryStream(header);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PlayWorkerProtocol.ReadControlAsync(stream, TestContext.Current.CancellationToken));
    }

    /// <summary>The frame reader preserves pixels and rejects stale sequence numbers.</summary>
    [Fact]
    public async Task FrameRoundTripsAndRejectsDuplicateSequence()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var session = Guid.NewGuid();
        using var stream = new MemoryStream();
        byte[] pixels = [4, 5, 6, 255];
        await PlayWorkerProtocol.WriteFrameAsync(stream, session, 2, 3, 4, 5, 1, 1, pixels, 9, cancellation);

        stream.Position = 0;
        var frame = (await PlayWorkerProtocol.ReadServerMessageAsync(stream, session, 2, 3, 0, cancellation)).Frame!;
        Assert.Equal(4L, frame.Sequence);
        Assert.Equal(5L, frame.CompletedTimestamp);
        Assert.Equal(9L, frame.AppliedInputSequence);
        Assert.Equal(pixels, frame.Bgra);

        stream.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PlayWorkerProtocol.ReadServerMessageAsync(stream, session, 2, 3, frame.Sequence, cancellation));
    }

    /// <summary>The shared server reader dispatches frames and runtime JSON in sequence order.</summary>
    [Fact]
    public async Task ServerMessagesRoundTripInSharedSequence()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var session = Guid.NewGuid();
        var root = new Node { Name = "Fresh" };
        var staleCommand = new PlayRuntimeCommand(session, 2, 3, 0, 1, root.Id, null, nameof(Node.Name), "\"Changed\"");
        var stale = PlayRuntimeState.Apply(root, 1, staleCommand, out var revision);
        var json = JsonSerializer.SerializeToUtf8Bytes(stale, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var stream = new MemoryStream();
        byte[] pixels = [1, 2, 3, 4];
        await PlayWorkerProtocol.WriteFrameAsync(stream, session, 2, 3, 1, 5, 1, 1, pixels, 0, cancellation);
        await PlayWorkerProtocol.WriteRuntimeAsync(stream, session, 2, 3, 2, json, cancellation);

        stream.Position = 0;
        var frame = await PlayWorkerProtocol.ReadServerMessageAsync(stream, session, 2, 3, 0, cancellation);
        var state = await PlayWorkerProtocol.ReadServerMessageAsync(stream, session, 2, 3, frame.Sequence, cancellation);

        Assert.Equal(1, frame.Sequence);
        Assert.Equal(pixels, frame.Frame!.Bgra);
        Assert.Equal(2, state.Sequence);
        var result = JsonSerializer.Deserialize<PlayRuntimeResult>(state.RuntimeJson!,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.False(result.Accepted);
        Assert.Equal(1, revision);
        Assert.Equal("Fresh", root.Name);
        Assert.Equal("Fresh", result.Snapshot.Root.Name);
    }

    /// <summary>Startup and resize requests share one bound: sides up to the maximum, frames up to the byte cap.</summary>
    [Theory]
    [InlineData(1280f, 720f, true)]
    [InlineData(8192f, 2048f, true)]
    [InlineData(8192f, 8192f, false)]
    [InlineData(8193f, 720f, false)]
    [InlineData(0f, 720f, false)]
    [InlineData(-1f, 720f, false)]
    [InlineData(float.NaN, 720f, false)]
    public void ResizeDimensionsUseTheStartupBounds(float width, float height, bool valid)
    {
        Assert.Equal(valid, PlayWorkerProtocol.TryReadDimensions(width, height, out _, out _));
    }

    /// <summary>The safe-area control parses four integers, clamps negatives and ignores anything else.</summary>
    [Theory]
    [InlineData("0,141,0,102", true, 0, 141, 0, 102)]
    [InlineData("-5,10,-1,3", true, 0, 10, 0, 3)]
    [InlineData("1,2,3", false, 0, 0, 0, 0)]
    [InlineData("1,2,3,4,5", false, 0, 0, 0, 0)]
    [InlineData("a,2,3,4", false, 0, 0, 0, 0)]
    [InlineData("1.5,2,3,4", false, 0, 0, 0, 0)]
    [InlineData("", false, 0, 0, 0, 0)]
    [InlineData(null, false, 0, 0, 0, 0)]
    public void SafeAreaControlParsesDefensively(string? value, bool valid, int left, int top, int right, int bottom)
    {
        Assert.Equal(valid, PlayWorkerProtocol.TryReadSafeArea(value, out var insets));
        Assert.Equal(new SafeAreaInsets(left, top, right, bottom), insets);
    }

    /// <summary>The text a safe-area control carries parses back to the same insets.</summary>
    [Fact]
    public void SafeAreaFormatRoundTrips()
    {
        var insets = new SafeAreaInsets(1, 2, 3, 4);

        Assert.True(PlayWorkerProtocol.TryReadSafeArea(PlayWorkerProtocol.FormatSafeArea(insets), out var parsed));
        Assert.Equal(insets, parsed);
    }

    /// <summary>A runtime snapshot larger than the control limit is accepted up to the frame limit.</summary>
    [Fact]
    public async Task RuntimeSnapshotLargerThanControlLimitRoundTrips()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var session = Guid.NewGuid();
        var json = new byte[PlayWorkerProtocol.MaximumControlLength + 1];
        json.AsSpan().Fill((byte)'x');
        using var stream = new MemoryStream();
        await PlayWorkerProtocol.WriteRuntimeAsync(stream, session, 2, 3, 1, json, cancellation);

        stream.Position = 0;
        var message = await PlayWorkerProtocol.ReadServerMessageAsync(stream, session, 2, 3, 0, cancellation);

        Assert.Equal(json, message.RuntimeJson);
    }
}
