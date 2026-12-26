namespace Gaya.Plugin.Turian;

/// <summary>
/// Edits the selected node: its own members, then one section per component, built by
/// <see cref="InspectorForms"/> and drawn by <see cref="FormRenderer"/>. An asset selected in the
/// browser is edited here too — its data payload, or the import settings its importer declares — and so is a selection
/// an <see cref="IInspectorSource"/> describes, whose own setters record its undo steps.
/// </summary>
sealed partial class InspectorPanel(NodeInspectorController inspector, AssetManager assets,
    ReferencePicker references, AssetRevealService reveal, AssetInspectionService inspections,
    InspectorSettings settings, Vulkan vulkan, AssetPreviewCatalog previews, UndoService undo, AssetAutoSave autoSave,
    PrefabOverrideOperations prefabOperations, PrefabStage prefabStage, AssetDatabase database,
    LayerFilter? layers = null, InspectorSourceCatalog? sources = null, IDocumentService? documents = null,
    StudioLocalization? localization = null, AssetTypeCatalog? types = null)
    : IPanel, IDisposable
{
    readonly StudioLocalization text = localization ?? new StudioLocalization();
    readonly ReferenceDrawer referenceDrawer = new(references, inspector, reveal);
    readonly LayerFilter layerFilter = layers ?? new LayerFilter();
    readonly AssetPreviewView preview = new(vulkan, database, previews, localization);
    readonly PrefabOverrideTracker overrides =
        new(id => PrefabInstances.ReadPrefabJson(database, id));
    bool trackingEdits;
    IReadOnlyList<string> validationWarnings = [];

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => text.T(source);

    readonly HashSet<string> collapsed = [];
    bool foldedSigning;
    readonly FormDrawers drawers = new(TurianForms.Drawers);
    IDisposable? referenceRegistration;
    FormRenderContext? formContext;
    bool fieldOverridden;

    FormModel model = FormModel.Empty;
    object? builtFor;
    int builtComponents;
    bool assetDirty;
    bool applyRequested;
    bool revertRequested;
    bool addOpen;
    Rect addAnchor;
    Vector2 addMenuAt;
    bool overrideMenuOpen;
    Vector2 overrideMenuAt;
    Action<FlyoutBuilder>? overrideMenu;
    Component? removeRequest;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        CacheClipboard(gui);

        var target = FrameSelection(gui);
        if (target is null)
        {
            ReleaseSubjectForm();
            return;
        }

        if (Locked)
        {
            RecordLockedSelection();
        }

        if (target is AssetInspection inspection)
        {
            if (inspection.Target is { } payload)
            {
                DrawValidation(gui, payload);
            }

            RenderAsset(gui, inspection);
            return;
        }

        PrepareForm(gui, target);
        DrawValidation(gui, target);

        // Everything that can write to the selection, so an edit of several subjects is one step.
        using (GroupSubjectEdits(gui, target))
        {
            RenderForm(gui, target);

            referenceDrawer.DrawPendingPicker(gui);
            DrawAddComponentMenu(gui);
            gui.CascadeMenu(ref overrideMenuOpen, overrideMenuAt, menu => overrideMenu?.Invoke(menu));
        }

        if (removeRequest is { } removing)
        {
            removeRequest = null;
            RemoveComponents(removing);
        }
    }

    void RecordLockedSelection()
    {
        foreach (var node in frameNodes)
        {
            undo.RecordObject(node, "Edit Selection");
            foreach (var component in node.Components)
            {
                undo.RecordObject(component, "Edit Selection");
            }
        }
        undo.RecordInspections(frameAssets, "Edit Selection");
    }

    /// <summary>
    /// The panel's form context: kept for the panel's lifetime so fold state survives frames, with references drawn
    /// through this panel's picker and the prefab-override mark of the field being drawn.
    /// </summary>
    FormRenderContext FormContext => formContext ??= CreateFormContext();

    FormRenderContext CreateFormContext()
    {
        drawers.Add(TagDrawer.Handles, new TagDrawer(layerFilter, undo));
        drawers.Add(LayerDrawer.Handles, new LayerDrawer(layerFilter, undo));
        drawers.Add(PropertyTrackDrawer.Handles, new PropertyTrackDrawer(T));
        drawers.Add(HumanoidBoneMapDrawer.Handles, new HumanoidBoneMapDrawer(ModelSkeleton, text));
        referenceRegistration = drawers.Add(ReferenceDrawer.Handles, referenceDrawer);
        return new FormRenderContext
        {
            Drawers = drawers,
            Collapsed = collapsed,
            CanInline = TurianForms.CanInline,
            IsModified = _ => fieldOverridden,
            FieldDecorator = DrawField,
            Translate = T,
        };
    }

    void PrepareForm(Gui gui, object target)
    {
        if (!trackingEdits)
        {
            assets.AssetAltered += OnAssetAltered;
            trackingEdits = true;
        }

        overrides.Track(frameNodes.Count > 1 ? null : target as Node);
        var components = (target as Node)?.Components.Count ?? 0;
        var allComponents = frameNodes.Sum(node => node.Components.Count);
        if (gui.Pass == Pass.Pass1Build && NeedsRebuild(target, components, allComponents))
        {
            RebuildForm(target, components);
        }
    }

    void RenderForm(Gui gui, object target)
    {
        using var form = gui.Node().Expand().Direction(Axis.Vertical).Gap(4f).Padding(6f, 4f).Enter();
        TurianForms.ApplyStyle(gui);
        gui.DropTarget<ScriptDragPayload>("inspector/component-drop", canAccept: CanDropScript, onDrop: DropScript);
        gui.ScrollY();

        // The node's own section is the header: always open, with the active toggle beside the
        // name. Components keep their fold.
        var sections = model.Sections;
        for (var i = 0; i < sections.Count; i++)
        {
            if (i == 0 && target is Node)
            {
                RenderHeader(gui, sections[i]);
            }
            else
            {
                // Every component after the first sits under a rule, which also separates it from the header.
                if (i > 0)
                {
                    RenderDivider(gui, i);
                }

                RenderSection(gui, sections[i], i);
            }

            if (i == 0 && target is Node node && ReferenceEquals(node, overrides.InstanceRoot))
            {
                RenderPrefabBar(gui, node);
            }
        }

        if (target is Node && !ShowsReadOnlyScene)
        {
            RenderAddComponent(gui);
        }
    }

    void DrawValidation(Gui gui, object target)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            validationWarnings = ValidationWarnings(target);
        }

        for (var i = 0; i < validationWarnings.Count; i++)
        {
            using (gui.Node(-1, Theme.Scale(24f), $"inspector/layers/warning/{i}").ExpandWidth().Enter())
            {
                gui.DrawText(validationWarnings[i], Theme.Text(11f), Theme.InkDim);
            }
        }
    }

    /// <summary>A labelled button, dimmed and inert while it has nothing to do; the caller translates the label.</summary>
    static bool TextButton(Gui gui, string label, string id, bool enabled)
    {
        using (gui.Node(Theme.Scale(70f), Theme.Scale(20f), id).BlockInput().AlignContentX(0.5f)
                   .AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = enabled && interactable.OnHover();

            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(hot ? Theme.Border : Theme.Panel, 3);
            }

            gui.DrawText(label, Theme.Text(12), enabled ? Theme.Ink : Theme.InkDim);

            return gui.Pass == Pass.Pass2Render && hot && interactable.OnClick();
        }
    }

    /// <summary>
    /// The node's identity line — active toggle and name together — followed by its remaining members.
    /// </summary>
    void RenderHeader(Gui gui, FormSection section)
    {
        var active = section.EnabledField;
        var name = section.Fields.FirstOrDefault(f => f.ValueType == typeof(string) && f.Name == "Name");

        using (gui.Node(-1, Theme.Scale(24f), "inspector/header").ExpandWidth().Direction(Axis.Horizontal)
                   .Padding(6, 2).Gap(6f).Enter())
        {
            // The name box and the active toggle cannot turn bold, so their overrides mark the header's margin.
            RenderHeaderOverride(gui, section.Target);

            if (section.Target is Node identified && frameNodes.Count <= 1)
            {
                RenderNodeLink(gui, identified);
            }

            if (active is not null)
            {
                Toggle(gui, active, "inspector/header/active");
            }

            if (name is not null)
            {
                RenderName(gui, name);
            }
            else
            {
                gui.DrawText(T(section.Title), Theme.Text(13), Theme.Ink, centerInRect: false);
            }
            if (frameNodes.Count > 1)
            {
                gui.DrawText(text.T("{0, plural, one {# Object} other {# Objects}}", frameNodes.Count), Theme.Text(11),
                    Theme.InkDim);
            }
        }

        using (gui.Node(-1, -1, "inspector/header/fields").ExpandWidth().Direction(Axis.Vertical)
                   .Padding(8, 2).Gap(2f).Enter())
        {
            var rest = section with { Fields = [.. section.BodyFields.Where(f => f != name)], EnabledField = null };
            gui.FormBody(rest, "inspector/header/body", FormContext);
        }
    }

    /// <summary>
    /// The node's icon as a link: a click selects the inspected node in the scene tree, which brings it back
    /// into focus there when the inspector is locked on it while the selection moved elsewhere.
    /// </summary>
    void RenderNodeLink(Gui gui, Node node)
    {
        using (gui.Node(Theme.Scale(20f), Theme.Scale(20f), "inspector/header/link").AlignContentX(0.5f)
                   .AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            gui.CurrentNode.Cursor(PointerCursor.Hand);
            if (gui.Pass == Pass.Pass2Render && hot)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3);
            }

            _ = gui.ThemedIcon(Icons.SceneNode, Theme.Text(13), hot ? 1f : 0.8f);
            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
            {
                inspector.Select(node);
            }
        }
    }

    void RenderHeaderOverride(Gui gui, object target)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (!overrides.IsOverridden(target, nameof(Node.Name)) && !overrides.IsOverridden(target, nameof(Node.IsActive)))
        {
            return;
        }

        var rect = gui.CurrentNode.Rect;
        gui.DrawRect(new Rect(rect.X, rect.Y + 2f, 2f, rect.H - 4f), Theme.Accent);
    }

    static void RenderName(Gui gui, FormField name)
    {
        var current = name.HasMixedValue ? string.Empty : name.GetValue() as string ?? string.Empty;
        if (name.IsReadOnly)
        {
            gui.DrawText(current, Theme.Text(13), Theme.Ink, centerInRect: false);
            return;
        }

        var edited = current;
        gui.TextInput(ref edited, id: "inspector/header/name",
            placeholder: name.HasMixedValue ? "—" : "").ExpandWidth().Height(Theme.Scale(20f)).Padding(4);
        if (gui.Pass == Pass.Pass2Render && !string.Equals(edited, current, StringComparison.Ordinal))
        {
            name.SetValue(edited);
        }
    }

    void RenderSection(Gui gui, FormSection section, int index)
    {
        var isOpen = !collapsed.Contains(section.Title);

        using (gui.Node(-1, Theme.Scale(22f), $"inspector/section{index}").ExpandWidth()
                   .Direction(Axis.Horizontal)
                   .Padding(6, 0).Gap(4f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Panel, 3);
                var header = gui.GetInteractable();
                if (header.OnClick())
                {
                    Fold(section.Title);
                }

                if (header.OnClick(MouseButton.Right) && section.Target is Component clicked)
                {
                    OpenComponentMenu(gui, clicked);
                }
            }

            using (gui.Node(10, Theme.Scale(22f), $"inspector/section{index}/arrow")
                       .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
            {
                FormControls.FoldArrow(gui, isOpen);
            }

            // The component's own on/off switch, beside its name. It blocks the
            // header behind it so ticking the box does not also fold the section.
            if (section.EnabledField is { } enabled)
            {
                Toggle(gui, enabled, $"inspector/section{index}/enabled");
            }

            // A component the instance added reads "+ Title"; one with overridden values has a bold title.
            var title = overrides.IsAdded(section.Target)
                ? $"+ {T(section.Title)}" : T(section.Title);
            var overridden = section.Target is IdObject owner
                && overrides.Diff?.HasOverrides(owner.Id) == true;
            gui.DrawText(title, Theme.Text(12), Theme.Ink, centerInRect: false,
                effects: FormControls.Emphasis(overridden, Theme.Ink));

            using (gui.Node().Expand().Enter()) { }

            if (section is { Removable: true, Target: Component component }
                && FormControls.SmallButton(gui, "×", $"inspector/section{index}/remove"))
            {
                removeRequest = component;
            }
        }

        if (!isOpen)
        {
            return;
        }

        using (gui.Node(-1, -1, $"inspector/section{index}/fields").ExpandWidth()
                   .Direction(Axis.Vertical).Padding(8, 2).Gap(2f).Enter())
        {
            gui.FormBody(section, $"inspector/section{index}/body", FormContext);
        }
    }

    void OnAssetEdited(AssetInspection inspection)
    {
        assetDirty = true;
        autoSave.MarkChanged(inspection);
        undo.MarkAltered();
        undo.Flush();
        if (Locked)
        {
            RecordLockedSelection();
        }
    }


    /// <summary>A bool field as a checkbox that swallows the click, for use inside a clickable header.</summary>
    static void Toggle(Gui gui, FormField field, string id)
    {
        using (gui.Node(Theme.Scale(16f), Theme.Scale(16f), id).BlockInput().Enter())
        {
            var current = !field.HasMixedValue && field.GetValue() is true;
            var next = current;
            gui.Checkbox(ref next, mixed: field.HasMixedValue, enabled: !field.IsReadOnly);

            if (gui.Pass == Pass.Pass2Render && next != current)
            {
                field.SetValue(next);
            }
        }
    }

    void Fold(string title)
    {
        if (!collapsed.Add(title))
        {
            collapsed.Remove(title);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        assets.AssetAltered -= OnAssetAltered;
        ReleaseSubjectForm();
        foreach (var icon in presentationIcons.Values) { icon.Image?.Dispose(); }
        presentationIcons.Clear();
        referenceRegistration?.Dispose();
        preview.Dispose();
    }
}
