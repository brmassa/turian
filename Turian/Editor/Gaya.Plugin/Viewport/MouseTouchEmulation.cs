namespace Gaya.Plugin.Turian;

/// <summary>
/// Turns the left mouse button into one finger: press over the display begins the touch, dragging moves it, and
/// releasing the button ends it wherever the pointer is.
/// </summary>
sealed class MouseTouchEmulation
{
    /// <summary>The id of the one emulated finger.</summary>
    public const int FingerId = 0;

    // Moves closer than this (squared, in render pixels) to the last sent position are not worth an event.
    const float MoveThreshold = 1e-4f;

    bool down;
    Vector2 last;

    /// <summary>Whether the emulated finger is on the screen.</summary>
    public bool IsDown => down;

    /// <summary>Advances the finger by this frame's button and pointer state.</summary>
    /// <param name="sink">Receives the touch events.</param>
    /// <param name="leftDown">Whether the left mouse button is held.</param>
    /// <param name="overDisplay">Whether the pointer is over the display and may begin a touch.</param>
    /// <param name="render">The pointer in render pixels, valid even outside the display.</param>
    public void Update(IPlayInputSink sink, bool leftDown, bool overDisplay, Vector2 render)
    {
        if (!down)
        {
            if (leftDown && overDisplay)
            {
                down = true;
                last = render;
                sink.TouchDown(FingerId, render);
            }

            return;
        }

        if (!leftDown)
        {
            Release(sink);
        }
        else if (Vector2.DistanceSquared(render, last) > MoveThreshold)
        {
            last = render;
            sink.TouchMove(FingerId, render);
        }
    }

    /// <summary>Lifts the finger if it is down.</summary>
    /// <param name="sink">Receives the touch end.</param>
    public void Release(IPlayInputSink sink)
    {
        if (down)
        {
            down = false;
            sink.TouchUp(FingerId);
        }
    }

    /// <summary>Forgets the finger without sending anything, for when the receiver is gone.</summary>
    public void Reset() => down = false;
}
