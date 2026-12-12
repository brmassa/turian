namespace Gaya.Plugin.Turian;

/// <summary>
/// The Game view's preset dropdown with its trailing "Add Preset…" entry, shared by the Game panel's menu and the
/// Settings page. Creating a preset asset, listing the project's presets and shortening long names live here.
/// </summary>
/// <param name="catalog">The built-in and project presets; null lists the built-ins only.</param>
/// <param name="localization">Translates the built-in names and the add entry.</param>
/// <param name="services">Creates the preset asset for the add entry.</param>
sealed class GameViewPresetPicker(GameViewPresetCatalog? catalog, StudioLocalization localization,
    IServiceProvider services)
{
    // The room the labels get until the first render pass has measured the dropdown.
    const float assumedWidth = 200f;

    readonly Dictionary<string, float> widths = [];

    /// <summary>Every selectable preset, before the add entry.</summary>
    public IReadOnlyList<GameViewPreset> Presets => catalog?.Presets ?? GameViewPresets.BuiltIn;

    /// <summary>The preset with the id, or Free when unknown.</summary>
    public GameViewPreset Find(string? id) => catalog?.Find(id) ?? GameViewPresets.Find(id, Presets);

    /// <summary>The dropdown entry that creates a preset.</summary>
    public string AddPresetLabel => localization.T("Add Preset…");

    /// <summary>The name a preset shows: built-ins translated, project presets starred.</summary>
    public string Label(GameViewPreset preset) => preset.Custom ? "★ " + preset.Name : localization.T(preset.Name);

    /// <summary>
    /// Draws the dropdown filling the width it is given, in both passes. Long names are shortened rather than the node
    /// clipped, because a clip would also hide the open list, which floats below.
    /// </summary>
    /// <param name="gui">The GUI being drawn.</param>
    /// <param name="currentId">The id of the selected preset.</param>
    /// <param name="id">A node id unique to this dropdown.</param>
    /// <returns>The id of the preset the user picked or just created; null when nothing changed.</returns>
    public string? Draw(Gui gui, string? currentId, string id)
    {
        var presets = Presets;
        var selected = Math.Max(0, presets.ToList().FindIndex(p => p.Id == Find(currentId).Id));
        var next = selected;
        // The compact metrics forms draw with, as Autoformers' own enum dropdowns use, so the row matches its neighbours.
        var rowHeight = gui.ControlStyle.CompactHeight;
        using (gui.Node(-1, rowHeight, id).ExpandWidth().Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFontSize, float>(gui.ControlStyle.CompactFontSize));
            if (gui.Pass == Pass.Pass2Render)
            {
                widths[id] = gui.CurrentNode.Rect.W;
            }

            var textWidth = widths.GetValueOrDefault(id, assumedWidth) - DropdownChrome(gui);
            gui.Dropdown([.. presets.Select(Label).Append(AddPresetLabel).Select(l => FitLabel(gui, l, textWidth))],
                ref next, id: $"{id}/list").ExpandWidth().Height(rowHeight);
        }

        if (next == selected)
        {
            return null;
        }

        var picked = ResolvePreset(presets, next, out var add);
        return add ? AddPreset() : picked;
    }

    /// <summary>
    /// Maps a preset dropdown index to what it means: the preset id when it names a preset, or null when it is the
    /// trailing "Add Preset…" entry or out of range.
    /// </summary>
    /// <param name="presets">The presets listed before the add entry.</param>
    /// <param name="index">The dropdown's selected index.</param>
    /// <param name="add">True when the index is the add entry.</param>
    public static string? ResolvePreset(IReadOnlyList<GameViewPreset> presets, int index, out bool add)
    {
        add = index == presets.Count;
        return index >= 0 && index < presets.Count ? presets[index].Id : null;
    }

    /// <summary>What a Guinevere dropdown adds around its label: both paddings, the arrow and a gap.</summary>
    static float DropdownChrome(Gui gui) => (gui.ControlStyle.Spacing * 3f) + 12f;

    /// <summary>The label, cut short with an ellipsis when it is wider than the room a dropdown gives its text.</summary>
    internal static string FitLabel(Gui gui, string label, float maxWidth)
    {
        var size = gui.ControlStyle.FontSize;
        if (gui.MeasureTextWidth(label, size) <= maxWidth)
        {
            return label;
        }

        var length = label.Length;
        while (length > 0 && gui.MeasureTextWidth(label[..length] + "…", size) > maxWidth)
        {
            length--;
        }

        if (length > 0 && char.IsHighSurrogate(label[length - 1]))
        {
            length--;
        }

        return label[..length].TrimEnd() + "…";
    }

    /// <summary>Creates a preset asset in the project and returns its id, or null (after logging) when it fails.</summary>
    string? AddPreset()
    {
        var log = services.GetService<ILogger>();
        var creation = services.GetService<AssetCreationCatalog>();
        var project = services.GetService<SettingsService>()?.Settings;
        if (creation is null || project is null)
        {
            log?.LogWarning("A Game view preset cannot be created without an open project");
            return null;
        }

        if (GameViewPresets.CreateAsset(creation, project.AssetsAbsoluteDir, services.GetService<AssetImporter>())
            is not var (id, path))
        {
            log?.LogWarning("The Game view preset asset could not be created");
            return null;
        }

        catalog?.Invalidate();
        services.GetService<AssetOpenService>()?.OpenCreated(path);
        return id;
    }
}

/// <summary>
/// Gives the Game View settings page's Preset row the preset dropdown instead of a text field. The dropdown is one row
/// tall, so the row is too.
/// </summary>
/// <param name="picker">Draws the dropdown.</param>
sealed class GameViewPresetFieldEditor(GameViewPresetPicker picker) : ISettingsFieldEditor
{
    /// <inheritdoc />
    public float Rows => 1f;

    /// <summary>Registers the editor for the page's preset member.</summary>
    /// <param name="editors">The host's custom settings editors.</param>
    public void Register(ISettingsFieldEditors editors) =>
        editors.Register(GameViewSettings.PageId, nameof(GameViewSettings.PresetId), this);

    /// <inheritdoc />
    public void Draw(Gui gui, SettingsFieldContext field)
    {
        if (picker.Draw(gui, field.Value as string, field.Id) is { } picked)
        {
            field.SetValue(picked);
        }
    }
}
