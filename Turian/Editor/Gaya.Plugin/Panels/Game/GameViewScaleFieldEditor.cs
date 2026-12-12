namespace Gaya.Plugin.Turian;

/// <summary>
/// Gives the Game View settings page's Scale row a slider over the allowed range instead of a number field. It edits
/// the stored manual scale, which applies while Fit to Screen is off.
/// </summary>
sealed class GameViewScaleFieldEditor : ISettingsFieldEditor
{
    /// <inheritdoc />
    public float Rows => 1f;

    /// <summary>Registers the editor for the page's scale member.</summary>
    /// <param name="editors">The host's custom settings editors.</param>
    public void Register(ISettingsFieldEditors editors) =>
        editors.Register(GameViewSettings.PageId, nameof(GameViewSettings.Scale), this);

    /// <inheritdoc />
    public void Draw(Gui gui, SettingsFieldContext field)
    {
        var theme = ThemeTokens.Current;
        var value = field.Value is float stored ? stored : 1f;
        gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFontSize, float>(theme.Text(12f)));
        var slider = gui.Slider(ref value, GameViewLayout.MinScale, GameViewLayout.MaxScale, 0f, showValue: true,
            id: $"{field.Id}/slider");
        slider.Width(Size.Expand()).Height(theme.Scale(theme.RowHeight));
        if (slider.Changed)
        {
            field.SetValue(value);
        }
    }
}
