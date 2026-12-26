using Turian.Editor.Core.Play;

namespace Turian.Editor.Core;

/// <summary>A validated frame received from the Play worker.</summary>
/// <param name="SessionId">The session that produced the frame.</param>
/// <param name="Generation">The session generation.</param>
/// <param name="ProjectRevision">The launched project revision.</param>
/// <param name="Sequence">The increasing frame sequence.</param>
/// <param name="CompletedTimestamp">The worker's monotonic completion timestamp.</param>
/// <param name="Width">The frame width.</param>
/// <param name="Height">The frame height.</param>
/// <param name="Bgra">The raw premultiplied BGRA pixels.</param>
/// <param name="AppliedInputSequence">The last input control sequence the worker applied before rendering the frame.</param>
public sealed record PlayWorkerFrame(Guid SessionId, long Generation, long ProjectRevision, long Sequence,
    long CompletedTimestamp, int Width, int Height, byte[] Bgra, long AppliedInputSequence);

/// <summary>Version 5 local Studio Play worker message framing.</summary>
public static class PlayWorkerProtocol
{
    /// <summary>Wire protocol version.</summary>
    public const ushort Version = 5;

    /// <summary>Maximum framed control message size.</summary>
    public const int MaximumControlLength = 1_048_576;

    /// <summary>Maximum image payload size.</summary>
    public const int MaximumFrameLength = 64 * 1024 * 1024;

    /// <summary>Maximum supported image side.</summary>
    public const int MaximumDimension = 8192;

    // Version, type, session, generation, revision, sequence, timestamp, width, height, payload length, applied input.
    const int HeaderLength = 71;

    /// <summary>Whether a worker image size is within the supported side and frame byte limits.</summary>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <returns>True when the size can be captured and framed.</returns>
    public static bool IsValidDimensions(uint width, uint height) =>
        width is > 0 and <= MaximumDimension && height is > 0 and <= MaximumDimension &&
        (long)width * height * 4 <= MaximumFrameLength;

    /// <summary>Reads a control's X and Y fields as a width and height, rejecting anything not valid.</summary>
    /// <param name="x">The requested width.</param>
    /// <param name="y">The requested height.</param>
    /// <param name="width">The validated width, or zero.</param>
    /// <param name="height">The validated height, or zero.</param>
    /// <returns>True when both values are whole sizes accepted by <see cref="IsValidDimensions"/>.</returns>
    public static bool TryReadDimensions(float? x, float? y, out uint width, out uint height)
    {
        width = 0;
        height = 0;
        if (x is not { } w || y is not { } h || !(w >= 1 && h >= 1 && w <= MaximumDimension && h <= MaximumDimension))
        {
            return false;
        }

        width = (uint)w;
        height = (uint)h;
        return IsValidDimensions(width, height);
    }

    /// <summary>The prefix of an "input" control's Button that marks a touch: "touch:began", "touch:moved" or "touch:ended".</summary>
    public const string TouchPrefix = "touch:";

    /// <summary>Formats the Button value of a touch "input" control; the finger id travels in TouchId, the position in X and Y.</summary>
    /// <param name="phase">Began, Moved or Ended; any other phase is not part of the protocol.</param>
    /// <returns>The Button text, or null for an unsupported phase.</returns>
    public static string? FormatTouchButton(TouchPhase phase) => phase switch
    {
        TouchPhase.Began => TouchPrefix + "began",
        TouchPhase.Moved => TouchPrefix + "moved",
        TouchPhase.Ended => TouchPrefix + "ended",
        _ => null,
    };

    /// <summary>
    /// Applies a touch "input" control to the worker's input source. A Button that is not a touch is left alone;
    /// a touch with an unknown phase, a missing id, or (for began and moved) a missing or non-finite position is
    /// consumed and ignored.
    /// </summary>
    /// <param name="input">The worker's input source.</param>
    /// <param name="button">The control's Button field.</param>
    /// <param name="touchId">The control's finger id.</param>
    /// <param name="x">The control's X in render pixels.</param>
    /// <param name="y">The control's Y in render pixels.</param>
    /// <returns>True when the control was a touch, so the caller must not treat it as a mouse event.</returns>
    public static bool TryApplyTouch(BufferedInputSource input, string? button, int? touchId, float? x, float? y)
    {
        if (button is null || !button.StartsWith(TouchPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (touchId is not { } id)
        {
            return true;
        }

        var phase = button[TouchPrefix.Length..];
        if (phase == "ended")
        {
            input.PushTouchUp(id);
        }
        else if (phase is "began" or "moved" && x is { } px && y is { } py && float.IsFinite(px) && float.IsFinite(py))
        {
            if (phase == "began")
            {
                input.PushTouchDown(id, new Vector2(px, py));
            }
            else
            {
                input.PushTouchMove(id, new Vector2(px, py));
            }
        }

        return true;
    }

    /// <summary>Writes safe-area insets as the "l,t,r,b" text a "safe-area" control carries.</summary>
    /// <param name="insets">The insets in pixels.</param>
    /// <returns>Four comma-separated integers.</returns>
    public static string FormatSafeArea(SafeAreaInsets insets) =>
        string.Create(CultureInfo.InvariantCulture, $"{insets.Left},{insets.Top},{insets.Right},{insets.Bottom}");

    /// <summary>Reads a "safe-area" control's "l,t,r,b" text; negative values clamp to zero.</summary>
    /// <param name="value">The control's text value.</param>
    /// <param name="insets">The parsed insets, or default.</param>
    /// <returns>True when the text holds exactly four integers.</returns>
    public static bool TryReadSafeArea(string? value, out SafeAreaInsets insets)
    {
        insets = default;
        var parts = value?.Split(',');
        if (parts is not { Length: 4 })
        {
            return false;
        }

        Span<int> numbers = stackalloc int[4];
        for (var i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }

            numbers[i] = Math.Max(number, 0);
        }

        insets = new SafeAreaInsets(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    /// <summary>Reads one length-prefixed JSON control message.</summary>
    public static async Task<byte[]> ReadControlAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaximumControlLength)
        {
            throw new InvalidDataException("Invalid Play worker control message length.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return payload;
    }

    /// <summary>Writes one length-prefixed JSON control message.</summary>
    public static async Task WriteControlAsync(Stream stream, ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (payload.Length is <= 0 or > MaximumControlLength)
        {
            throw new InvalidDataException("Invalid Play worker control message length.");
        }

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a bounded frame with the binary header and raw BGRA pixels. The applied input sequence is the last
    /// input control the worker had applied before rendering the frame.
    /// </summary>
    public static async Task WriteFrameAsync(Stream stream, Guid sessionId, long generation, long revision,
        long sequence, long completedTimestamp, int width, int height, ReadOnlyMemory<byte> bgra,
        long appliedInputSequence, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (sessionId == Guid.Empty || generation < 0 || revision < 0 || sequence <= 0 || appliedInputSequence < 0 ||
            width is <= 0 or > MaximumDimension || height is <= 0 or > MaximumDimension ||
            bgra.Length != checked(width * height * 4) || bgra.Length > MaximumFrameLength)
        {
            throw new InvalidDataException("Invalid Play worker frame.");
        }

        var header = new byte[sizeof(int) + HeaderLength];
        var bodyLength = HeaderLength + bgra.Length;
        BinaryPrimitives.WriteInt32LittleEndian(header, bodyLength);
        var body = header.AsSpan(sizeof(int));
        BinaryPrimitives.WriteUInt16LittleEndian(body, Version);
        body[2] = 1;
        sessionId.TryWriteBytes(body[3..19]);
        BinaryPrimitives.WriteInt64LittleEndian(body[19..27], generation);
        BinaryPrimitives.WriteInt64LittleEndian(body[27..35], revision);
        BinaryPrimitives.WriteInt64LittleEndian(body[35..43], sequence);
        BinaryPrimitives.WriteInt64LittleEndian(body[43..51], completedTimestamp);
        BinaryPrimitives.WriteUInt32LittleEndian(body[51..55], (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(body[55..59], (uint)height);
        BinaryPrimitives.WriteInt32LittleEndian(body[59..63], bgra.Length);
        BinaryPrimitives.WriteInt64LittleEndian(body[63..71], appliedInputSequence);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bgra, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a clipboard update in the shared server stream.</summary>
    public static async Task WriteClipboardAsync(Stream stream, Guid sessionId, long generation, long revision,
        long sequence, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(text);
        var payload = Encoding.UTF8.GetBytes(text);
        if (sessionId == Guid.Empty || generation < 0 || revision < 0 || sequence <= 0 ||
            payload.Length > MaximumControlLength)
        {
            throw new InvalidDataException("Invalid Play worker clipboard message.");
        }

        var header = new byte[sizeof(int) + HeaderLength];
        BinaryPrimitives.WriteInt32LittleEndian(header, HeaderLength + payload.Length);
        var body = header.AsSpan(sizeof(int));
        BinaryPrimitives.WriteUInt16LittleEndian(body, Version);
        body[2] = 3;
        sessionId.TryWriteBytes(body[3..19]);
        BinaryPrimitives.WriteInt64LittleEndian(body[19..27], generation);
        BinaryPrimitives.WriteInt64LittleEndian(body[27..35], revision);
        BinaryPrimitives.WriteInt64LittleEndian(body[35..43], sequence);
        BinaryPrimitives.WriteInt64LittleEndian(body[43..51], Stopwatch.GetTimestamp());
        BinaryPrimitives.WriteInt32LittleEndian(body[59..63], payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        if (payload.Length > 0)
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a length-prefixed runtime snapshot response in the shared server stream.</summary>
    public static async Task WriteRuntimeAsync(Stream stream, Guid sessionId, long generation, long revision,
        long sequence, ReadOnlyMemory<byte> json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (sessionId == Guid.Empty || generation < 0 || revision < 0 || sequence <= 0 ||
            json.Length is <= 0 or > MaximumFrameLength)
        {
            throw new InvalidDataException("Invalid Play worker runtime message.");
        }
        var header = new byte[sizeof(int) + HeaderLength];
        BinaryPrimitives.WriteInt32LittleEndian(header, HeaderLength + json.Length);
        var body = header.AsSpan(sizeof(int));
        BinaryPrimitives.WriteUInt16LittleEndian(body, Version);
        body[2] = 2;
        sessionId.TryWriteBytes(body[3..19]);
        BinaryPrimitives.WriteInt64LittleEndian(body[19..27], generation);
        BinaryPrimitives.WriteInt64LittleEndian(body[27..35], revision);
        BinaryPrimitives.WriteInt64LittleEndian(body[35..43], sequence);
        BinaryPrimitives.WriteInt64LittleEndian(body[43..51], Stopwatch.GetTimestamp());
        BinaryPrimitives.WriteInt32LittleEndian(body[59..63], json.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a <see cref="PoseStream"/> message, empty when nothing moved, in the shared server stream.</summary>
    public static async Task WritePosesAsync(Stream stream, Guid sessionId, long generation, long revision,
        long sequence, ReadOnlyMemory<byte> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (sessionId == Guid.Empty || generation < 0 || revision < 0 || sequence <= 0 || !PoseStream.IsValid(records.Span))
        {
            throw new InvalidDataException("Invalid Play worker pose message.");
        }

        var header = new byte[sizeof(int) + HeaderLength];
        BinaryPrimitives.WriteInt32LittleEndian(header, HeaderLength + records.Length);
        var body = header.AsSpan(sizeof(int));
        BinaryPrimitives.WriteUInt16LittleEndian(body, Version);
        body[2] = 4;
        sessionId.TryWriteBytes(body[3..19]);
        BinaryPrimitives.WriteInt64LittleEndian(body[19..27], generation);
        BinaryPrimitives.WriteInt64LittleEndian(body[27..35], revision);
        BinaryPrimitives.WriteInt64LittleEndian(body[35..43], sequence);
        BinaryPrimitives.WriteInt64LittleEndian(body[43..51], Stopwatch.GetTimestamp());
        BinaryPrimitives.WriteInt32LittleEndian(body[59..63], records.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(records, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads and validates one frame or runtime snapshot response.</summary>
    public static async Task<PlayWorkerServerMessage> ReadServerMessageAsync(Stream stream, Guid expectedSessionId,
        long expectedGeneration, long expectedRevision, long previousSequence,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var prefix = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
        var bodyLength = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (bodyLength < HeaderLength || bodyLength > HeaderLength + MaximumFrameLength)
        {
            throw new InvalidDataException("Invalid Play worker server message length.");
        }
        var header = await ReadHeaderAsync(stream, cancellationToken).ConfigureAwait(false);
        if (!header.Follows(expectedSessionId, expectedGeneration, expectedRevision, previousSequence)
            || !header.Fits(bodyLength))
        {
            throw new InvalidDataException("Invalid or out-of-order Play worker server message.");
        }

        var payload = new byte[header.PayloadLength];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return ToMessage(header, payload);
    }

    static async Task<ServerHeader> ReadHeaderAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[HeaderLength];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        return new ServerHeader(
            BinaryPrimitives.ReadUInt16LittleEndian(header),
            header[2],
            new Guid(header.AsSpan(3, 16)),
            BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(19)),
            BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(27)),
            BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(35)),
            BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(43)),
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(51)),
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(55)),
            BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(59)),
            BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(63)));
    }

    // The fixed fields before a server message's payload; type 1 is a frame, 2 runtime JSON, 3 clipboard, 4 poses.
    readonly record struct ServerHeader(ushort Version, byte Type, Guid Session, long Generation, long Revision,
        long Sequence, long Timestamp, uint Width, uint Height, int PayloadLength, long AppliedInput)
    {
        public bool Follows(Guid session, long generation, long revision, long previousSequence) =>
            Version == PlayWorkerProtocol.Version && Session == session && Generation == generation
            && Revision == revision && Sequence > previousSequence && Timestamp >= 0;

        public bool Fits(int bodyLength) =>
            PayloadLength >= 0 && bodyLength == HeaderLength + PayloadLength
            && (Type == 1 ? IsFrame() : Width == 0 && Height == 0 && IsDataLength());

        bool IsFrame() =>
            Width is not (0 or > MaximumDimension) && Height is not (0 or > MaximumDimension)
            && PayloadLength == checked((int)(Width * Height * 4)) && PayloadLength <= MaximumFrameLength;

        bool IsDataLength() => Type switch
        {
            2 => PayloadLength is > 0 and <= MaximumFrameLength,
            3 => PayloadLength <= MaximumControlLength,
            4 => PayloadLength <= PoseStream.MaximumLength,
            _ => false,
        };
    }

    static PlayWorkerServerMessage ToMessage(in ServerHeader header, byte[] payload)
    {
        if (header.Type == 4 && !PoseStream.IsValid(payload))
        {
            throw new InvalidDataException("Invalid Play worker pose message.");
        }

        return header.Type switch
        {
            1 => new PlayWorkerServerMessage(header.Sequence,
                new PlayWorkerFrame(header.Session, header.Generation, header.Revision, header.Sequence,
                    header.Timestamp, (int)header.Width, (int)header.Height, payload, header.AppliedInput), null),
            2 => new PlayWorkerServerMessage(header.Sequence, null, payload),
            4 => new PlayWorkerServerMessage(header.Sequence, null, null) { Poses = payload },
            _ => new PlayWorkerServerMessage(header.Sequence, null, null) { ClipboardText = DecodeClipboard(payload) },
        };
    }

    static string DecodeClipboard(byte[] payload)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(payload);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Play worker clipboard text is not valid UTF-8.", error);
        }
    }
}

/// <summary>A frame, runtime response, or clipboard update received from the Play worker.</summary>
public sealed record PlayWorkerServerMessage(long Sequence, PlayWorkerFrame? Frame, byte[]? RuntimeJson)
{
    /// <summary>The text the worker copied to the clipboard, when the message is a clipboard update.</summary>
    public string? ClipboardText { get; init; }

    /// <summary>The <see cref="PoseStream"/> records, when the message answers a pose request.</summary>
    public byte[]? Poses { get; init; }
}
