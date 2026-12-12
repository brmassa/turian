namespace Gaya.Host;

/// <summary>
/// Maximizing one panel: the dock space draws a transient one-panel layout instead of the active one, so the panel keeps
/// its tab header while the saved arrangement is never touched.
/// </summary>
public sealed partial class Workbench
{
    /// <summary>A maximized panel and the throwaway layout that holds only it.</summary>
    sealed record Maximized(string PanelId, DockLayout Layout);

    /// <summary>The width of the tab-strip maximize button before scaling.</summary>
    const float MaximizeButtonWidth = 24f;

    Maximized? maximized;
    Maximized? frameMaximized;

    /// <summary>The panel that fills the whole dock space, or null when the normal layout shows.</summary>
    public string? MaximizedPanelId => maximized?.PanelId;

    /// <summary>
    /// Maximizes a panel after showing it, or restores the normal layout when null. An unknown panel, or one the active
    /// document's layout does not allow, leaves things as they are.
    /// </summary>
    /// <param name="panelId">The panel to maximize, or null to restore.</param>
    public void SetMaximizedPanel(string? panelId)
    {
        if (panelId is null)
        {
            maximized = null;
            return;
        }

        if (!descriptors.TryGetValue(panelId, out var descriptor) || !descriptor.AllowedIn(activeSlot.Kind))
        {
            return;
        }

        ShowPanel(panelId);
        if (maximized?.PanelId == panelId)
        {
            return;
        }

        var layout = new DockLayout();
        layout.DockAtEdge(panelId, DockZone.Center);
        maximized = new Maximized(panelId, layout);
    }

    /// <summary>Maximizes the focused panel, or restores the layout when it is the maximized one.</summary>
    void ToggleMaximizeFocusedPanel()
    {
        var focused = app.Focus.ActivePanelId;
        SetMaximizedPanel(focused == MaximizedPanelId ? null : focused);
    }

    /// <summary>The action the maximize control offers for a panel: restore when it fills the dock, else maximize.</summary>
    string MaximizeLabel(bool restoring) => restoring ? T("Restore Panel") : T("Maximize Panel");

    /// <summary>
    /// Draws the tab-strip button that maximizes the panel, or restores the layout when it is the maximized one.
    /// Its glyph shows the state the click leads to.
    /// </summary>
    /// <param name="gui">The GUI being drawn.</param>
    /// <param name="panelId">The group's active panel.</param>
    void MaximizeButton(Gui gui, string panelId)
    {
        var restoring = frameMaximized?.PanelId == panelId;
        using (gui.Node(Theme.Scale(MaximizeButtonWidth), -1, $"dock/maximize/{panelId}").ExpandHeight().BlockInput()
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            if (hot && gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            gui.Icon(gui.ResolveIcon(restoring ? Icons.Restore : Icons.Maximize), Theme.Text(13f), null,
                hot ? 1f : 0.75f);
            gui.Tooltip(gui.CurrentNode, MaximizeLabel(restoring));
            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
            {
                SetMaximizedPanel(restoring ? null : panelId);
            }
        }
    }

    /// <summary>Drops the maximized state once its panel is closed or no longer resolvable in the active layout.</summary>
    void ClearMaximizedIfGone()
    {
        if (maximized is { } current && (!activeSlot.Layout.Contains(current.PanelId) || Panel(current.PanelId) is null))
        {
            maximized = null;
        }
    }

    /// <summary>
    /// Draws the dock space: the frame's layout, or the maximized panel alone. Closing the maximized panel's tab closes
    /// the panel itself in the real layout.
    /// </summary>
    void DrawDock(Gui gui)
    {
        if (frameMaximized is not { } current)
        {
            var guarded = SnapshotGuarded(gui);
            gui.DockSpace(frameSlot.Layout, PanelInfo, RenderPanel, RenderTabStripActions);
            ReviewClosed(gui, guarded);
            return;
        }

        gui.DockSpace(current.Layout, PanelInfo, RenderPanel, RenderTabStripActions);
        if (gui.Pass == Pass.Pass2Render && !current.Layout.Contains(current.PanelId))
        {
            maximized = null;
            ClosePanel(current.PanelId);
        }
    }

    /// <summary>Registers the maximize command with its default binding.</summary>
    void RegisterMaximizeCommand()
    {
        app.Commands.Register(new CommandDescriptor(ShellCommands.ToggleMaximizePanel, L("View: Toggle Maximize Panel"),
            _ => ToggleMaximizeFocusedPanel(), _ => descriptors.ContainsKey(app.Focus.ActivePanelId))
        {
            MenuLabel = L("Maximize Panel"),
            DynamicLabel = _ => MaximizeLabel(app.Focus.ActivePanelId == MaximizedPanelId),
        });
        app.Shortcuts.Add(new KeyBinding(ShellCommands.ToggleMaximizePanel, KeyboardKey.Space, KeyModifiers.Shift));
    }
}
