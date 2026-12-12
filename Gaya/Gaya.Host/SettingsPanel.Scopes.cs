namespace Gaya.Host;

/// <summary>The scope labels and the per-scope form projection of a page that cascades.</summary>
sealed partial class SettingsPanel
{
    sealed record FormState(object Target, SettingsScope Scope, object Projection,
        Dictionary<string, object?> Baseline, FormModel Model);

    static string ScopeLabel(SettingsScope value) => value switch
    {
        SettingsScope.User => L("Global"),
        SettingsScope.Workspace => L("Workspace"),
        SettingsScope.Personal => L("Personal Workspace"),
        _ => value.ToString(),
    };

    /// <summary>A member a plugin draws itself: a column as tall as its editor needs, in the same form style.</summary>
    void CustomEditor(Gui gui, SettingsPageDescriptor page, FormField field, string id, ISettingsFieldEditor editor)
    {
        var context = new SettingsFieldContext(page, field.Name, id, field.GetValue, value => field.SetValue(value));
        // Fills the editor column like the generic editors, so it lines up with them whatever the label column's width.
        using (gui.Node(-1, -1, $"{id}/editor").ExpandWidth().Direction(Axis.Vertical).Gap(4f).Enter())
        {
            SettingsStyle.ApplyFormStyle(gui);
            editor.Draw(gui, context);
        }
    }

    object Projection(SettingsPageDescriptor page)
    {
        var type = page.Target.GetType();
        var constructor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, Type.EmptyTypes, modifiers: null);
        var projection = constructor is null
            ? type.GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page.Target, null)!
            : Activator.CreateInstance(type, nonPublic: true)!;
        RefreshProjection(page, projection, []);
        return projection;
    }

    void RefreshProjection(SettingsPageDescriptor page, object projection, Dictionary<string, object?> baseline)
    {
        var values = page.Defaults.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        foreach (var layer in page.Layers.TakeWhile(layer => layer != scope).Append(scope))
        {
            foreach (var member in page.Defaults.Keys)
            {
                if (settings.TryRead(page.Id, member, layer, out var value))
                {
                    values[member] = value;
                }
            }
        }

        SettingsDefaults.Restore(projection, values);
        baseline.Clear();
        foreach (var pair in SettingsDefaults.Capture(projection))
        {
            baseline[pair.Key] = pair.Value;
        }
    }

    void WriteProjection(SettingsPageDescriptor page, object projection, Dictionary<string, object?> baseline,
        FormModel model)
    {
        var values = SettingsDefaults.Capture(projection);
        foreach (var member in model.Sections.SelectMany(section => section.BodyFields)
                     .Select(field => field.Name).Distinct(StringComparer.Ordinal))
        {
            if (!values.TryGetValue(member, out var value))
            {
                continue;
            }

            if (baseline.TryGetValue(member, out var previous) && Equals(previous, value))
            {
                continue;
            }

            var change = settings.Write(page.Id, member, scope, value);
            if (change.Succeeded)
            {
                baseline[member] = value;
            }
            else
            {
                log.LogWarning("Settings: {Page}.{Member}: {Error}", page.Id, member, change.Error);
            }
        }
    }

}
