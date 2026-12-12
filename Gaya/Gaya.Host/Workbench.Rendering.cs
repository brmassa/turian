using System.Numerics;

namespace Gaya.Host;

/// <summary>
/// The application shell. Owns nothing product-specific: it renders a menu bar, a dock space and a
/// status bar entirely from the contribution registries in a <see cref="GayaApplication"/>. Panels
/// are instantiated once via their factories and cached.
/// </summary>
public sealed partial class Workbench
{
    bool frameNativeTitlebar;
    readonly HashSet<(string PanelId, string Message)> panelFailures = [];

    /// <summary>
    /// Advances every plugin once per drawn frame. A play session has to keep running while its
    /// panel is behind another dock tab, so the pump lives here rather than in a panel.
    /// </summary>
    void TickPlugins(float deltaTime)
    {
        foreach (var plugin in app.Plugins)
        {
            try
            {
                plugin.Tick(app.Services, deltaTime);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Plugin {Plugin} threw while ticking", plugin.GetType().Name);
            }
        }
    }

    /// <summary>
    /// Draws a slot's chrome contributions in one strip. The strip is skipped entirely when nothing is
    /// registered, so a bare workbench has no empty band under its menu.
    /// </summary>
    void ChromeStrip(Gui gui, ChromeSlot slot)
    {
        var items = ChromeFor(slot);
        if (items.Count == 0)
        {
            return;
        }

        var height = Theme.Scale(items.Max(item => item.Height > 0 ? item.Height : Theme.HeaderHeight));

        using (gui.Node(-1, height, $"chrome/{slot}").ExpandWidth().Direction(Axis.Horizontal).Enter())
        {
            foreach (var item in items)
            {
                using (gui.Node(-1, height, $"chrome/{slot}/{item.Id}").Expand().Enter())
                {
                    RenderChrome(gui, item);
                }
            }
        }
    }

    IChromeItem ResolveChrome(ChromeDescriptor descriptor)
    {
        if (chromeInstances.TryGetValue(descriptor.Id, out var item))
        {
            return item;
        }

        try
        {
            item = descriptor.Factory(app.Services);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Chrome {ChromeId} could not be created", descriptor.Id);
            var chromeId = descriptor.Id;
            item = new BrokenChrome(() => T("{0} failed to load — see the log.", chromeId));
        }

        chromeInstances[descriptor.Id] = item;
        return item;
    }

    /// <summary>Offers the active panel its dock group's remaining tab-strip space in both GUI passes.</summary>
    void RenderTabStripActions(DockTabStrip strip, Gui gui)
    {
        var panelId = strip.ActivePanelId;
        if (panelId is null || !descriptors.TryGetValue(panelId, out var descriptor))
        {
            return;
        }

        try
        {
            TrackFocus(gui, panelId);
            var free = strip.FreeArea;
            var space = new Rect(free.X, free.Y, Math.Max(0f, free.W - Theme.Scale(MaximizeButtonWidth)), free.H);
            var context = new PanelHeaderContext(panelId, T(descriptor.Title), space,
                app.Focus.ActivePanelId == panelId, app.Services);
            using (gui.Node(space.W, -1, $"dock/header/{panelId}").ExpandHeight().Direction(Axis.Horizontal)
                       .AlignContentX(1f).Enter())
            {
                InDocumentScope(gui, descriptor, "header", panel => panel.RenderHeader(gui, context));
            }

            MaximizeButton(gui, panelId);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Panel {PanelId} header could not be rendered", panelId);
        }
    }

    /// <summary>Stands in for chrome whose factory threw, matching how a broken panel is handled.</summary>
    sealed class BrokenChrome(Func<string> message) : IChromeItem
    {
        public void Render(Gui gui) =>
            gui.DrawText(message(), ThemeTokens.Current.Text(12), ThemeTokens.Current.Error);
    }

    DockPanelInfo? PanelInfo(string panelId) =>
        descriptors.TryGetValue(panelId, out var descriptor) ? new DockPanelInfo(T(descriptor.Title)) : null;

    void RenderPanel(string panelId, Gui gui)
    {
        if (!descriptors.TryGetValue(panelId, out var descriptor))
        {
            return;
        }

        // No padding here: a panel that scrolls wants its scrollbar on its own border, so each panel
        // pads its own content instead.
        using (gui.Node().Expand().Enter())
        {
            TrackFocus(gui, panelId);
            InDocumentScope(gui, descriptor, "body", panel => RenderPanelBody(gui, panelId, panel));
        }
    }

    /// <summary>Draws a panel's body; a throw is logged once per message and drawn in place, not fatal.</summary>
    void RenderPanelBody(Gui gui, string panelId, IPanel panel)
    {
        try
        {
            panel.Render(gui);
        }
        catch (Exception ex)
        {
            if (panelFailures.Add((panelId, ex.Message)))
            {
                log.LogError(ex, "Panel {PanelId} threw while rendering", panelId);
            }

            gui.DrawText(T("{0} threw while rendering — see the log.", panelId), ThemeTokens.Current.Text(12),
                ThemeTokens.Current.Error);
        }
    }

    /// <summary>
    /// Focus follows the pointer press, the way an IDE's panels do: pressing anywhere inside a panel
    /// makes it the one panel-scoped shortcuts are matched against.
    /// </summary>
    void TrackFocus(Gui gui, string panelId)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (!Pressed(gui.Input))
        {
            return;
        }

        if (!gui.CurrentNode.Rect.Contains(gui.Input.MousePosition))
        {
            return;
        }

        app.Focus.Focus(panelId);
    }

    static bool Pressed(IInputHandler input) =>
        input.IsMouseButtonPressed(MouseButton.Left)
        || input.IsMouseButtonPressed(MouseButton.Right)
        || input.IsMouseButtonPressed(MouseButton.Middle);

    /// <inheritdoc />
    public IPanel? Panel(string panelId)
    {
        if (!descriptors.TryGetValue(panelId, out var descriptor) || !descriptor.AllowedIn(activeSlot.Kind))
        {
            return null;
        }

        return Resolve(descriptor, app.Documents.Active);
    }

    /// <inheritdoc />
    public string Title(string panelId) =>
        descriptors.TryGetValue(panelId, out var descriptor) ? T(descriptor.Title) : panelId;

    /// <summary>
    /// Dispatches this frame's key press. A focused text field swallows it, so typing an <c>s</c> into
    /// a rename box never also saves, except for bindings that work in text input (Save), which commit the field first; Escape cancels an armed chord and closes the palette.
    /// </summary>
    void HandleShortcuts(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        var input = gui.Input;
        if (input.IsKeyPressed(KeyboardKey.Escape))
        {
            app.Shortcuts.CancelPending();
            paletteOpen = false;
        }

        if (app.Shortcuts.IsCapturing)
        {
            return;
        }

        var commandId = app.Shortcuts.DispatchFrame(input, app.Focus.ActivePanelId, gui.Focus.IsTextInputFocused,
            out var commitFirst);
        if (commitFirst)
        {
            // Releasing focus commits the field; the command runs next frame, on what it committed.
            gui.Focus.ClearFocus();
            gui.RequestFrame();
        }

        if (commandId is not null)
        {
            ExecuteCommand(commandId);
        }
    }

    void MenuBar(Gui gui)
    {
        var t = Theme;
        var height = Math.Max(24f, t.Scale(t.MenuHeight));
        if (gui.Pass == Pass.Pass1Build)
        {
            gui.Platform.TryGet<IWindowChromeCapability>(out var window);
            frameNativeTitlebar = NativeTitlebar || window?.CanMove == false;
        }

        using (gui.AppBar(windowControls: !frameNativeTitlebar,
                   nativeTitlebar: frameNativeTitlebar, resizable: true, minimumWindowSize: new Vector2(640, 400)))
        {
            // Guinevere controls without a size of their own inherit this, so they follow the Appearance text size.
            gui.CurrentNodeScope.Set(new LayoutNodeScopeTextSize { Value = t.Text(t.FontSize) });
            using (gui.Node(-1, height, "menubar").Direction(Axis.Horizontal).Enter())
            {
                gui.CurrentNodeScope.Set([
                    ControlStyles.Value<ControlFieldHeight, float>(height),
                    ControlStyles.Value<ControlCompactFontSize, float>(t.Text(13f)),
                ]);
                gui.MenuBar(BuildMenus).Height(height);
            }

            gui.Node().ExpandWidth();
            foreach (var item in ChromeFor(ChromeSlot.MenuBar))
            {
                using (gui.Node(-1, height, $"chrome/MenuBar/{item.Id}")
                           .Direction(Axis.Horizontal).AlignContentY(0.5f).Enter())
                {
                    RenderChrome(gui, item);
                }
            }
        }
    }

    void BuildMenus(MenuBarBuilder bar)
    {
        bar.Collapsible();
        foreach (var (menuId, label) in TopLevelMenus())
        {
            var id = menuId;
            bar.Menu(label, menu =>
            {
                if (id == MenuIds.View)
                {
                    BuildViewMenu(menu);
                }
                else
                {
                    BuildItems(menu, [.. app.Menus.ItemsFor(id)], depth: 0);
                }
            });
        }
    }

    /// <summary>The View menu is always offered: the workbench fills it with the panel list itself.</summary>
    bool HasItems(string menuId) => menuId == MenuIds.View || app.Menus.ItemsFor(menuId).Any();

    /// <summary>
    /// The menu titles to draw: the well-known ones that have items, in their fixed order, then any a
    /// plugin declared — which is how a user-code <c>Tools</c> menu appears.
    /// </summary>
    IEnumerable<(string MenuId, string Label)> TopLevelMenus()
    {
        foreach (var menuId in MenuOrder.Where(HasItems))
        {
            yield return (menuId, T(MenuLabels[menuId]));
        }

        foreach (var (menuId, label) in app.Menus.DeclaredMenus)
        {
            if (!MenuLabels.ContainsKey(menuId) && HasItems(menuId))
            {
                yield return (menuId, T(label));
            }
        }
    }

}
