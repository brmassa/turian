namespace Gaya.Plugin.Turian;

/// <summary>Pointer navigation of a scene preview: orbit, zoom, pan and reset.</summary>
sealed partial class AssetPreviewView
{
    readonly PreviewOrbit orbit = new();
    bool hovered;

    void Navigate(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            ListenForZoom(gui);
            return;
        }

        var interactable = gui.GetInteractable();
        hovered = interactable.OnHover();
        ResetOnDoubleClick(gui, interactable);
        Drag(gui, interactable);
    }

    void ListenForZoom(Gui gui) =>
        // Listening at the root: overlay slots span the window and are the wheel's target, not the preview.
        // Preventing the event keeps the inspector from scrolling.
        gui.RootNode!.On<ScrollEvent>(e =>
        {
            if (!hovered)
            {
                return;
            }

            orbit.ZoomBy(e.Delta);
            e.PreventDefault();
            gui.RequestFrame();
        });

    void ResetOnDoubleClick(Gui gui, InteractableElement interactable)
    {
        if (interactable.OnClick(out var clicks) && clicks == 2)
        {
            orbit.Reset();
            gui.RequestFrame();
        }
    }

    void Drag(Gui gui, InteractableElement interactable)
    {
        // One button per frame: asking about a button that is up ends the drag the other one holds.
        var button = gui.Input.IsMouseButtonDown(MouseButton.Middle) ? MouseButton.Middle : MouseButton.Left;
        if (!interactable.OnDrag(out var drag, button) || drag.FrameDelta == Vector2.Zero)
        {
            return;
        }

        if (Pans(gui, button))
        {
            Pan(gui, drag.FrameDelta);
        }
        else
        {
            orbit.Orbit(drag.FrameDelta);
            gui.RequestFrame();
        }
    }

    static bool Pans(Gui gui, MouseButton button) =>
        button == MouseButton.Middle || gui.Input.IsKeyDown(KeyboardKey.LeftShift)
        || gui.Input.IsKeyDown(KeyboardKey.RightShift);

    void Pan(Gui gui, Vector2 delta)
    {
        orbit.Pan(delta, service!.Camera, gui.CurrentNode.Rect.H);
        gui.RequestFrame();
    }
}
