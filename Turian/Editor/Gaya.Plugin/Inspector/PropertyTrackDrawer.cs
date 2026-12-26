namespace Gaya.Plugin.Turian;

/// <summary>Picks a property track's component, member and bone from lists, so no name is typed.</summary>
sealed class PropertyTrackDrawer(Func<string, string> translate) : IPropertyDrawer
{
    readonly Dictionary<string, int> frameSelections = new(StringComparer.Ordinal);
    (Guid Id, string Label)[] components = [];
    int assemblyCount;

    /// <summary>Whether the field is one of a property track's picked values.</summary>
    public static bool Handles(FormField field) => field.Target is PropertyTrack && field.Name
        is nameof(PropertyTrack.ComponentType) or nameof(PropertyTrack.Member) or nameof(PropertyTrack.Bone);

    /// <inheritdoc />
    public void Draw(Gui gui, FormField field, string id, FormRenderContext context) =>
        FormControls.Row(gui, field.Label, id, () => DrawValue(gui, field, id, context),
            context.IsModified?.Invoke(field) == true);

    /// <inheritdoc />
    public bool DrawValue(Gui gui, FormField field, string id, FormRenderContext context)
    {
        var (labels, values) = Choices(field);
        var current = field.HasMixedValue ? -1 : Array.IndexOf(values, field.GetValue());
        var next = current;
        if (gui.Pass == Pass.Pass2Render && frameSelections.TryGetValue(id, out var selection))
        {
            next = selection;
        }

        var theme = ThemeTokens.Current;
        gui.Dropdown([.. labels], ref next, placeholder: "—", enabled: !field.IsReadOnly, id: $"{id}/track")
            .ExpandWidth().Height(theme.Scale(theme.RowHeight));
        if (gui.Pass == Pass.Pass1Build)
        {
            frameSelections[id] = next;
            return true;
        }

        frameSelections.Remove(id);
        if (next >= 0 && next != current)
        {
            field.SetValue(values[next]);
        }

        return true;
    }

    /// <summary>The labels and values a field offers.</summary>
    internal (string[] Labels, object?[] Values) Choices(FormField field)
    {
        var track = (PropertyTrack)field.Target;
        return field.Name switch
        {
            nameof(PropertyTrack.Bone) => BoneChoices(),
            nameof(PropertyTrack.Member) => MemberChoices(track),
            _ => ComponentChoices(),
        };
    }

    (string[] Labels, object?[] Values) BoneChoices()
    {
        var bones = Enum.GetValues<HumanoidBone>();
        return ([translate("None"), .. bones.Select(static bone => bone.ToString())], [null, .. bones.Cast<object>()]);
    }

    static (string[] Labels, object?[] Values) MemberChoices(PropertyTrack track)
    {
        var members = TypeRegistry.TryGetType(track.ComponentType, out var type) && type is not null
            ? PropertyMembers.Of(type)
            : [];
        return ([.. members.Select(static member => $"{member.Name} ({member.ValueType.Name})")],
            [.. members.Select(static member => (object)member.Name)]);
    }

    (string[] Labels, object?[] Values) ComponentChoices()
    {
        var offered = Components();
        return ([.. offered.Select(static item => item.Label)], [.. offered.Select(static item => (object)item.Id)]);
    }

    // Scanned again only when an assembly was loaded, such as after the project's code is compiled.
    (Guid Id, string Label)[] Components()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        if (assemblies.Length == assemblyCount)
        {
            return components;
        }

        assemblyCount = assemblies.Length;
        var found = new Dictionary<Guid, string>();
        foreach (var type in ComponentRegistry.GetAvailableTypes(assemblies))
        {
            // The newest assembly wins, so a recompiled component is listed once.
            if (TypeRegistry.TryGetId(type, out var id))
            {
                found[id] = ComponentRegistry.GetMenuPath(type);
            }
        }

        return components = [.. found.Select(static pair => (pair.Key, pair.Value))
            .OrderBy(static item => item.Value, StringComparer.Ordinal)];
    }
}
