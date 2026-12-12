using TouchPhase = Turian.Engine.Core.TouchPhase;

namespace Gaya.Plugin.Turian;

/// <summary>Receives gameplay input from the embedded Game view.</summary>
interface IPlayInputSink
{
    void KeyDown(SilkKey key);
    void KeyUp(SilkKey key);
    void MouseDown(SilkMouseButton button);
    void MouseUp(SilkMouseButton button);
    void MouseMove(Vector2 position);
    void MouseScroll(float amount);

    /// <summary>A finger touched the screen at a render-pixel position.</summary>
    void TouchDown(int id, Vector2 position);

    /// <summary>A finger moved to a render-pixel position.</summary>
    void TouchMove(int id, Vector2 position);

    /// <summary>A finger lifted.</summary>
    void TouchUp(int id);

    void Clear();
}

/// <summary>Adapts the in-process input buffer to the Game view input contract.</summary>
sealed class BufferedPlayInputSink(BufferedInputSource input) : IPlayInputSink
{
    public void KeyDown(SilkKey key) => input.PushKeyDown(key);
    public void KeyUp(SilkKey key) => input.PushKeyUp(key);
    public void MouseDown(SilkMouseButton button) => input.PushMouseDown(button);
    public void MouseUp(SilkMouseButton button) => input.PushMouseUp(button);
    public void MouseMove(Vector2 position) => input.PushMouseMove(position);
    public void MouseScroll(float amount) => input.PushMouseScroll(amount);
    public void TouchDown(int id, Vector2 position) => input.PushTouchDown(id, position);
    public void TouchMove(int id, Vector2 position) => input.PushTouchMove(id, position);
    public void TouchUp(int id) => input.PushTouchUp(id);
    public void Clear() => input.Clear();
}

/// <summary>Forwards Game view input to the child process.</summary>
sealed class ProcessPlayInputSink(StudioPlayProcessSession session) : IPlayInputSink
{
    public void KeyDown(SilkKey key) => Send(key: key.ToString(), down: true);
    public void KeyUp(SilkKey key) => Send(key: key.ToString(), down: false);
    public void MouseDown(SilkMouseButton button) => Send(button: button.ToString(), down: true);
    public void MouseUp(SilkMouseButton button) => Send(button: button.ToString(), down: false);
    public void MouseMove(Vector2 position) => Send(x: position.X, y: position.Y);
    public void MouseScroll(float amount) => Send(scroll: amount);
    public void TouchDown(int id, Vector2 position) => _ = session.SendTouchAsync(TouchPhase.Began, id, position);
    public void TouchMove(int id, Vector2 position) => _ = session.SendTouchAsync(TouchPhase.Moved, id, position);
    public void TouchUp(int id) => _ = session.SendTouchAsync(TouchPhase.Ended, id, default);
    public void Clear() => _ = session.ReleaseAllAsync();

    void Send(string? key = null, bool? down = null, string? button = null, float? x = null,
        float? y = null, float? scroll = null) =>
        _ = session.SendInputAsync(key, down, button, x, y, scroll);
}
