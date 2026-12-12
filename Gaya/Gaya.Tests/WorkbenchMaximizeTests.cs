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

        public void RenderHeader(Gui gui, PanelHeaderContext context)
        {
            Headers++;
            Space = context.AvailableSpace;
        }

        internal Rect Space;
    }

    static LayoutNode Node(WorkbenchFrame frame, string id) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).Single(node => node.Id == id);

    static void Click(WorkbenchFrame frame, Vector2 position)
    {
        frame.Input.MousePosition.Returns(position);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        frame.Draw();
    }

    /// <summary>Clicking a group's tab-strip button maximizes its active panel, and clicking it again restores.</summary>
    [Fact]
    public void TabStripButtonMaximizesAndRestores()
    {
        using var frame = new WorkbenchFrame();
        Register(frame);
        frame.Draw();

        Click(frame, Node(frame, "dock/maximize/left").Rect.Center);
        Assert.Equal("left", frame.Workbench.MaximizedPanelId);

        Click(frame, Node(frame, "dock/maximize/left").Rect.Center);
        Assert.Null(frame.Workbench.MaximizedPanelId);
    }

    /// <summary>The header gets the free tab-strip area minus the button, which sits flush at its right.</summary>
    [Fact]
    public void HeaderSpaceExcludesTheButton()
    {
        using var frame = new WorkbenchFrame();
        var (left, _) = Register(frame);
        frame.Draw();

        var button = Node(frame, "dock/maximize/left").Rect;
        Assert.True(button.W > 0f);
        Assert.Equal(button.X, left.Space.X + left.Space.W, 0.5f);
        Assert.Equal(button.X + button.W, Node(frame, "dock/header/left").Rect.X + left.Space.W + button.W, 0.5f);
    }

    /// <summary>The View menu item is disabled without focus, then maximizes and restores the focused panel.</summary>
    [Fact]
    public void ViewMenuItemTogglesTheFocusedPanel()
    {
        using var frame = new WorkbenchFrame();
        var (left, _) = Register(frame);
        var rows = new List<ControlSemantics>();
        var sink = Substitute.For<IControlSemanticsSink>();
        sink.When(s => s.Publish(Arg.Any<ControlSemantics>())).Do(call => rows.Add(call.Arg<ControlSemantics>()));
        frame.Gui.ControlSemantics = sink;
        frame.Draw();

        var row = OpenViewMenu(frame, rows);
        Assert.Equal("Maximize Panel", row.Label);
        Assert.True(row.State.HasFlag(ControlVisualState.Disabled));
        Click(frame, new Vector2(-1, -1));

        Click(frame, left.Area.Center);
        row = OpenViewMenu(frame, rows);
        Assert.False(row.State.HasFlag(ControlVisualState.Disabled));
        Click(frame, row.Bounds.Center);
        Assert.Equal("left", frame.Workbench.MaximizedPanelId);

        row = OpenViewMenu(frame, rows);
        Assert.Equal("Restore Panel", row.Label);
        Click(frame, row.Bounds.Center);
        Assert.Null(frame.Workbench.MaximizedPanelId);
    }

    /// <summary>Opens the View menu and returns the row that toggles the focused panel's maximized state.</summary>
    static ControlSemantics OpenViewMenu(WorkbenchFrame frame, List<ControlSemantics> rows)
    {
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        frame.Input.MousePosition.Returns(new Vector2(-1, -1));
        frame.Draw();
        var menu = Node(frame, "menubar");
        frame.Input.MousePosition.Returns(menu.Rect.Position + new Vector2(15, 15));
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        frame.Draw();
        var view = rows.Last(static row => row.Label == "View" && row.Role == ControlRole.Menu);
        frame.Input.MousePosition.Returns(view.Bounds.Position + new Vector2(5, 5));
        frame.Draw();
        rows.Clear();
        frame.Draw();
        return rows.Last(static row => row.Id.StartsWith("/menubar/View/v0/i", StringComparison.Ordinal)
                                       && row.Label is "Maximize Panel" or "Restore Panel");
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
