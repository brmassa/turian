namespace Gaya.Host;

/// <summary>Projects the studio theme onto the controls the Settings panel draws with.</summary>
static class SettingsStyle
{
    static ThemeTokens Theme => ThemeTokens.Current;

    /// <summary>
    /// Sets the theme's row height, font size, label width and indent on the current node, under the control
    /// palette the workbench already applies, so the form editors beneath it match the rest of the studio.
    /// </summary>
    /// <param name="gui">The GUI whose current node takes the style.</param>
    /// <param name="labelWidth">The label column's width; the theme's 96 px when null.</param>
    public static void ApplyFormStyle(Gui gui, float? labelWidth = null)
    {
        gui.CurrentNodeScope.Set(new ILayoutNodeScopeValue[]
        {
            ControlStyles.Value<ControlCompactHeight, float>(Theme.Scale(Theme.RowHeight)),
            ControlStyles.Value<ControlCompactFontSize, float>(Theme.Text(12)),
            ControlStyles.Value<FormLabelWidth, float>(labelWidth ?? Theme.Scale(96f)),
            ControlStyles.Value<FormIndent, float>(Theme.Scale(12f)),
        });
    }
}
