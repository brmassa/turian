namespace Gaya.Tests;

/// <summary>Maximizing one panel: only it draws, the saved layout stays untouched, and the command toggles it.</summary>
[Collection(SerialTests.Name)]
public sealed class WorkbenchMaximizeTests
{
    sealed class Probe : IPanel
    {
        internal int Bodies;
        internal int Headers;
        internal Rect Area;

        public void Render(Gui gui)
        {
            Bodies++;
            Area = gui.CurrentNode.Rect;
        }

        public void RenderHeader(Gui gui, PanelHeaderContext context) => Headers++;
    }

    static (Probe Left, Probe Center) Register(WorkbenchFrame frame)
    {
        Probe left = new(), center = new();
        frame.Panels.Register(new PanelDescriptor("left", "Left", PanelPlacement.Left, _ => left));
        frame.Panels.Register(new PanelDescriptor("center", "Center", PanelPlacement.Center, _ => center));
        return (left, center);
    }

    /// <summary>Only the maximized panel renders, with its header, and restoring brings the other back.</summary>
    [Fact]
    public void MaximizedPanelIsTheOnlyOneDrawn()
    {
        using var frame = new WorkbenchFrame();
        var (left, center) = Register(frame);
        frame.Draw();
        var wide = left.Area.W;

        frame.Workbench.SetMaximizedPanel("left");
        left.Bodies = left.Headers = center.Bodies = 0;
        frame.Draw();

        Assert.Equal("left", frame.Workbench.MaximizedPanelId);
        Assert.Equal(2, left.Bodies);
        Assert.Equal(2, left.Headers);
        Assert.Equal(0, center.Bodies);
        Assert.True(left.Area.W > wide);

        frame.Workbench.SetMaximizedPanel(null);
        frame.Draw();
        Assert.Null(frame.Workbench.MaximizedPanelId);
        Assert.Equal(2, center.Bodies);
        Assert.Equal(wide, left.Area.W, 0.5f);
    }

    /// <summary>The saved layout is the same before, during and after maximizing.</summary>
    [Fact]
    public void MaximizingDoesNotChangeTheSavedLayout()
    {
        using var frame = new WorkbenchFrame();
        Register(frame);
        frame.Draw();
        var before = frame.Workbench.Layout.ToJson();

        frame.Workbench.SetMaximizedPanel("center");
        frame.Draw();
        Assert.Equal(before, frame.Workbench.Layout.ToJson());

        frame.Workbench.SetMaximizedPanel(null);
        frame.Draw();
        Assert.Equal(before, frame.Workbench.Layout.ToJson());
    }

    /// <summary>An unknown panel id leaves the layout and the maximized state as they were.</summary>
    [Fact]
    public void UnknownPanelIsIgnored()
    {
        using var frame = new WorkbenchFrame();
        var (_, center) = Register(frame);
        frame.Draw();
        center.Bodies = 0;
        frame.Workbench.SetMaximizedPanel("nope");
        Assert.Null(frame.Workbench.MaximizedPanelId);

        frame.Workbench.SetMaximizedPanel("center");
        frame.Workbench.SetMaximizedPanel("nope");
        frame.Draw();
        Assert.Equal("center", frame.Workbench.MaximizedPanelId);
        Assert.Equal(2, center.Bodies);
    }

    /// <summary>Closing the maximized panel clears the state.</summary>
    [Fact]
    public void ClosedPanelClearsTheMaximizedState()
    {
        using var frame = new WorkbenchFrame();
        Register(frame);
        frame.Draw();
        frame.Workbench.SetMaximizedPanel("left");
        frame.Draw();
        Assert.Equal("left", frame.Workbench.MaximizedPanelId);
        frame.Workbench.ClosePanel("left");
        frame.Draw();
        Assert.Null(frame.Workbench.MaximizedPanelId);
    }

    /// <summary>The command maximizes the focused panel and restores on the second run.</summary>
    [Fact]
    public void CommandTogglesTheFocusedPanel()
    {
        using var frame = new WorkbenchFrame();
        var (left, _) = Register(frame);
        frame.Draw();
        frame.Input.MousePosition.Returns(left.Area.Center);
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        frame.Draw();

        Assert.NotNull(frame.Commands.Find(ShellCommands.ToggleMaximizePanel));
        frame.Workbench.ExecuteCommand(ShellCommands.ToggleMaximizePanel);
        Assert.Equal("left", frame.Workbench.MaximizedPanelId);
        frame.Workbench.ExecuteCommand(ShellCommands.ToggleMaximizePanel);
        Assert.Null(frame.Workbench.MaximizedPanelId);
    }
}
