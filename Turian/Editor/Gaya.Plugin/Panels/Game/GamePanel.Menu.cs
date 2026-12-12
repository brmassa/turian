namespace Gaya.Plugin.Turian;

sealed partial class GamePanel
{
    // The menu's width beyond its label column: the control column and the popup's padding.
    const float menuWidth = 300f;

    bool menuOpen;
    Vector2 menuPosition;
    FormModel? menuModel;
    FormRenderContext? menuContext;
    GameViewPresetPicker? picker;

    /// <summary>
    /// The "more" button and its popup: the Game View settings as labelled rows, drawn by the same Autoformers path as
    /// the Settings page. Scale, Fit to Screen and Orientation live in the toolbar and are left out; Stats joins the
    /// rows while the toolbar has no room for it.
    /// </summary>
    bool MoreMenu(Gui gui, PanelHeaderContext context, GameViewSettings current, ThemeTokens theme)
    {
        var fields = MenuFields(context.Services, current);
        var rows = fields.Count + (toolbar.StatsInMenu ? 1 : 0);
        // The label column fits the longest translated label, so no label runs under its control.
        var labelWidth = Math.Clamp(
            fields.Select(RowTitle).Append(localization.T("Stats")).Max(label => gui.MeasureTextWidth(label, theme.Text(12f)))
            + theme.Scale(10f), theme.Scale(96f), theme.Scale(240f));
        var width = labelWidth + theme.Scale(menuWidth);
        var contentHeight = theme.Scale((rows * (theme.RowHeight + 2f)) + 16f);
        var titleBar = theme.Scale(24f);
        using (gui.Node(theme.Scale(28f), -1, $"{context.PanelId}/more").ExpandHeight().BlockInput()
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            if (gui.Pass == Pass.Pass2Render && interactable.OnHover())
            {
                gui.DrawBackgroundRect(theme.Hover);
            }

            TabMenu.DrawMenuIcon(gui, theme);
            gui.Tooltip(gui.CurrentNode, localization.T("More"), maxWidth: 320);
            if (gui.Pass == Pass.Pass2Render && interactable.OnClick())
            {
                var anchor = gui.CurrentNode.Rect;
                menuPosition = TabMenu.Clamp(new Vector2(anchor.X, anchor.Y + anchor.H), width,
                    contentHeight + titleBar, gui.RootNode!.Rect);
                menuOpen = true;
            }
        }

        var edited = false;
        var formContext = MenuContext(context.Services);
        var presets = Picker(context.Services);
        gui.Popup(ref menuOpen, () =>
            {
                using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(2f)).Enter())
                {
                    TurianForms.ApplyStyle(gui);
                    gui.CurrentNodeScope.Set(ControlStyles.Value<FormLabelWidth, float>(labelWidth));
                    foreach (var field in fields)
                    {
                        edited |= MenuRow(gui, field, current, formContext, presets);
                    }

                    if (toolbar.StatsInMenu)
                    {
                        edited |= CheckboxRow(gui, localization.T("Stats"), "game/more/stats",
                            viewport.ShowStatistics, value => viewport.ShowStatistics = value);
                    }
                }
            },
            title: localization.T("Game View"), position: menuPosition)
            .Width(width);
        return edited;
    }

    /// <summary>One labelled row of the menu; Preset draws the preset dropdown.</summary>
    bool MenuRow(Gui gui, FormField field, GameViewSettings current, FormRenderContext formContext,
        GameViewPresetPicker presets)
    {
        var id = $"game/more/{field.Name}";
        var title = RowTitle(field);
        var edited = false;
        switch (field.Name)
        {
            case nameof(GameViewSettings.PresetId):
                FormControls.Row(gui, title, id, () =>
                {
                    if (presets.Draw(gui, current.PresetId, $"{id}/picker") is { } picked)
                    {
                        current.PresetId = picked;
                        edited = true;
                    }
                });
                break;
            default:
                FormControls.Row(gui, title, id, () => gui.FormFieldEditor(field, $"{id}/value", formContext));
                break;
        }

        return edited;
    }

    /// <summary>The translated row label: the setting's title, as the Settings page shows it.</summary>
    string RowTitle(FormField field) => localization.T(
        field.Attribute<EditorSettingAttribute>() is { Path.Length: > 0 } setting ? setting.Path : field.Label);

    /// <summary>A labelled row holding a checkbox; <paramref name="apply"/> receives the new state when it is clicked.</summary>
    bool CheckboxRow(Gui gui, string label, string id, bool value, Action<bool> apply)
    {
        var edited = false;
        FormControls.Row(gui, label, id, () =>
        {
            using (gui.Node(Size.FitContent(), Size.FitContent()).Enter())
            {
                gui.CurrentNodeScope.Set(
                    ControlStyles.Value<ControlIndicatorSize, float>(ThemeTokens.Current.Text(12f) + 2f));
                if (gui.Checkbox(ref value, id: $"{id}/check"))
                {
                    apply(value);
                    edited = true;
                }
            }
        });
        return edited;
    }

    /// <summary>The settings' body fields in declaration order, built once so the rows keep their state.</summary>
    IReadOnlyList<FormField> MenuFields(IServiceProvider services, GameViewSettings current)
    {
        if (menuModel is null)
        {
            var editorSettings = services.GetRequiredService<IEditorSettings>();
            menuModel = FormBuilder.Build(current, new FormOptions
            {
                MutationNotifier = _ => editorSettings.NotifyChanged(GameViewSettings.PageId),
            });
        }

        return [.. menuModel.Sections.SelectMany(section => section.BodyFields).Where(static field =>
            field.Name is not (nameof(GameViewSettings.Scale) or nameof(GameViewSettings.FitToScreen)
                or nameof(GameViewSettings.Orientation)))];
    }

    /// <summary>The form context the Settings panel uses: studio translation and its field drawers.</summary>
    FormRenderContext MenuContext(IServiceProvider services) => menuContext ??= new FormRenderContext
    {
        Translate = text => localization.T(text),
        Drawers = services.GetService<ISettingsFieldEditors>()?.Drawers ?? FormDrawers.Default,
    };

    /// <summary>The preset dropdown, the one the Settings page uses when the plugin registered it.</summary>
    GameViewPresetPicker Picker(IServiceProvider services) =>
        picker ??= services.GetService<GameViewPresetPicker>() ?? new GameViewPresetPicker(catalog, localization, services);
}
