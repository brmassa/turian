namespace Turian.Tests;

/// <summary>Picks an entry of a drawn dropdown with the pointer.</summary>
static class DropdownPicker
{
    static IEnumerable<LayoutNode> Walk(LayoutNode node) => node.Children.SelectMany(Walk).Prepend(node);

    internal static void PickAnother(Gui gui, IInputHandler input, string button, Action draw)
    {
        var at = Walk(gui.RootNode!).First(node => node.Id == button).Rect.Center;
        Click(input, draw, at);
        Click(input, draw, at + new Vector2(0, 52));
    }

    static void Click(IInputHandler input, Action draw, Vector2 at)
    {
        input.MousePosition.Returns(at);
        draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        draw();
        draw();
    }
}
