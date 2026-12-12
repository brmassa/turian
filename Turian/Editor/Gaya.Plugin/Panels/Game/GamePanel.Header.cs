namespace Gaya.Plugin.Turian;

sealed partial class GamePanel
{
    const float overlayMenuWidth = 190f;

    bool overlayMenuOpen;
    Vector2 overlayMenuPosition;

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        var theme = ThemeTokens.Current;
        var changed = false;
        if (settings is not null)
        {
            changed |= PresetControls(gui, context.PanelId, settings, theme);
            changed |= PlayModeDropdown(gui, context.PanelId, settings, theme);
            OverlayMenu(gui, context, settings, theme, ref changed);
        }

        using (gui.Node(theme.Scale(48), -1, $"{context.PanelId}/stats").ExpandHeight().BlockInput()
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            if (gui.Pass == Pass.Pass2Render && interactable.OnHover())
            {
                gui.DrawBackgroundRect(theme.Hover);
            }

            gui.DrawText(localization.T("Stats"), theme.Text(11), viewport.ShowStatistics ? theme.Accent : theme.InkDim);
            if (gui.Pass == Pass.Pass2Render && interactable.OnClick())
            {
                viewport.ShowStatistics = !viewport.ShowStatistics;
            }
        }

        if (changed)
        {
            context.Services.GetRequiredService<IEditorSettings>().NotifyChanged(GameViewSettings.PageId);
        }
    }

    /// <summary>The preset dropdown, the rotate button and, for fixed-size presets, the scale slider and Fit toggle.</summary>
    bool PresetControls(Gui gui, string panelId, GameViewSettings current, ThemeTokens theme)
    {
        var changed = false;
        var presets = GameViewPresets.BuiltIn;
        var selected = Math.Max(0, presets.ToList().FindIndex(p => p.Id == current.PresetId));
        var next = selected;
        using (gui.Node(theme.Scale(170), -1, $"{panelId}/preset").ExpandHeight().AlignContentY(0.5f).Enter())
        {
            gui.Dropdown([.. presets.Select(p => localization.T(p.Name))], ref next, id: $"{panelId}/preset/list")
                .ExpandWidth().Height(theme.Scale(theme.RowHeight));
        }

        if (next != selected)
        {
            current.PresetId = presets[next].Id;
            changed = true;
        }

        var preset = presets[next];
        if (!GameViewLayout.CanRotate(preset))
        {
            return changed | DisabledRotate(gui, panelId, theme);
        }

        if (StudioControls.SmallTextButton(gui, localization.T("Rotate"), $"{panelId}/rotate", theme.Scale(52),
                localization.T("Swap landscape and portrait")))
        {
            current.Rotated = !current.Rotated;
            changed = true;
        }

        var scale = viewport.DisplayScale;
        using (gui.Node(theme.Scale(120), -1, $"{panelId}/scale").ExpandHeight().AlignContentY(0.5f).Enter())
        {
            var slider = gui.Slider(ref scale, GameViewLayout.MinScale, GameViewLayout.MaxScale, 0f, showValue: true,
                id: $"{panelId}/scale/slider");
            slider.Width(Size.Expand()).Height(theme.Scale(theme.RowHeight));
            if (slider.Changed)
            {
                current.Scale = scale;
                current.FitToScreen = false;
                changed = true;
            }
        }

        var fit = current.FitToScreen;
        using (gui.Node(-1, -1, $"{panelId}/fit").Width(Size.FitContent()).ExpandHeight().AlignContentY(0.5f)
                   .Enter())
        {
            if (gui.Toggle(ref fit, localization.T("Fit"), id: $"{panelId}/fit/toggle").Changed)
            {
                current.FitToScreen = fit;
                changed = true;
            }
        }

        return changed;
    }

    // Free and aspect presets have no landscape/portrait swap, so the button stays but cannot be pressed.
    bool DisabledRotate(Gui gui, string panelId, ThemeTokens theme)
    {
        using (gui.Node(theme.Scale(52), -1, $"{panelId}/rotate").ExpandHeight().AlignContentX(0.5f)
                   .AlignContentY(0.5f).Enter())
        {
            gui.DrawText(localization.T("Rotate"), theme.Text(11), theme.InkFaint);
        }

        return false;
    }

    /// <summary>The "Play Focused / Maximized / Unfocused" dropdown.</summary>
    bool PlayModeDropdown(Gui gui, string panelId, GameViewSettings current, ThemeTokens theme)
    {
        string[] names = [localization.T("Play Focused"), localization.T("Play Maximized"), localization.T("Play Unfocused")];
        var next = (int)current.PlayMode;
        using (gui.Node(theme.Scale(130), -1, $"{panelId}/playMode").ExpandHeight().AlignContentY(0.5f).Enter())
        {
            gui.Dropdown([.. names], ref next, id: $"{panelId}/playMode/list").ExpandWidth()
                .Height(theme.Scale(theme.RowHeight));
        }

        if (next == (int)current.PlayMode)
        {
            return false;
        }

        current.PlayMode = (GamePlayMode)next;
        return true;
    }

    /// <summary>The "Overlays" button and the popup holding the safe-area and device-frame toggles.</summary>
    void OverlayMenu(Gui gui, PanelHeaderContext context, GameViewSettings current, ThemeTokens theme, ref bool changed)
    {
        var contentHeight = theme.Scale(2 * theme.RowHeight + 6f + 16f);
        var titleBar = theme.Scale(24f);
        using (gui.Node(theme.Scale(64), -1, $"{context.PanelId}/overlays").ExpandHeight().BlockInput()
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            if (gui.Pass == Pass.Pass2Render && interactable.OnHover())
            {
                gui.DrawBackgroundRect(theme.Hover);
            }

            gui.DrawText(localization.T("Overlays"), theme.Text(11), overlayMenuOpen ? theme.Accent : theme.InkDim);
            if (gui.Pass == Pass.Pass2Render && interactable.OnClick())
            {
                var anchor = gui.CurrentNode.Rect;
                overlayMenuPosition = TabMenu.Clamp(new Vector2(anchor.X, anchor.Y + anchor.H),
                    theme.Scale(overlayMenuWidth), contentHeight + titleBar, gui.RootNode!.Rect);
                overlayMenuOpen = true;
            }
        }

        var edited = false;
        gui.Popup(ref overlayMenuOpen, () =>
            {
                using (gui.Node().Direction(Axis.Vertical).Gap(theme.Scale(2f)).Enter())
                {
                    var safeArea = current.ShowSafeArea;
                    if (gui.Toggle(ref safeArea, localization.T("Show Safe Area"), id: "game/overlays/safeArea").Changed)
                    {
                        current.ShowSafeArea = safeArea;
                        edited = true;
                    }

                    var frame = current.ShowDeviceFrame;
                    if (gui.Toggle(ref frame, localization.T("Show Device Frame"), id: "game/overlays/frame").Changed)
                    {
                        current.ShowDeviceFrame = frame;
                        edited = true;
                    }
                }
            },
            title: localization.T("Overlays"), position: overlayMenuPosition)
            .Width(theme.Scale(overlayMenuWidth)).Height(contentHeight + titleBar);
        changed |= edited;
    }
}
