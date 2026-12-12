namespace Gaya.Plugin.Turian;

/// <summary>The touch half of <see cref="GameViewport"/>: lets the mouse act as a finger on device presets.</summary>
sealed partial class GameViewport
{
    readonly MouseTouchEmulation touch = new();

    /// <summary>Whether the left mouse button currently drives a finger instead of the mouse channel.</summary>
    bool EmulatesTouch => gameView is { EmulateTouch: true } && viewPreset.Kind == GameViewPresetKind.Device;

    /// <summary>Drives the emulated finger while emulation is on, and lifts it when it turns off.</summary>
    void UpdateTouch(IInputHandler input, bool touching, bool overDisplay, Vector2 render, IPlayInputSink sink)
    {
        if (touching)
        {
            touch.Update(sink, input.IsMouseButtonDown(MouseButton.Left), overDisplay, render);
        }
        else
        {
            touch.Release(sink);
        }
    }
}
