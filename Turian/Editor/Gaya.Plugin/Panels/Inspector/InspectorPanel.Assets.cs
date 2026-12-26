namespace Gaya.Plugin.Turian;

sealed partial class InspectorPanel
{
    readonly Dictionary<string, Icon> presentationIcons = new(StringComparer.Ordinal);

    /// <summary>
    /// An asset: the file name, then what there is to edit about it — a data asset's own class, the
    /// way a ScriptableObject is edited, or the settings its importer reads when it bakes the file. Content is saved
    /// as it is edited; import settings wait for Apply, because applying them reimports the asset.
    /// </summary>
    void RenderAsset(Gui gui, AssetInspection inspection)
    {
        PrepareAssetForm(gui, inspection);

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(4f).Padding(6f, 4f).Enter())
        {
            TurianForms.ApplyStyle(gui);
            gui.ScrollY();
            RenderAssetName(gui, inspection);
            if (frameAssets.Count == 1)
            {
                preview.Draw(gui, inspection.Metadata);
                RenderAssetButtons(gui, inspection);
            }

            if (model.Sections.Count == 0)
            {
                return;
            }

            RenderAssetFields(gui, inspection);
            if (!inspection.IsPayload)
            {
                RenderAssetActions(gui);
            }
        }
        referenceDrawer.DrawPendingPicker(gui);
        ApplyAssetRequests();
    }

    // The buttons an inspector source adds to an asset, such as a graph's Open button. The asset's own fields stay as they are.
    void RenderAssetButtons(Gui gui, AssetInspection inspection)
    {
        if (sources?.SourceFor(inspection)?.Describe(inspection) is not { Actions: { Count: > 0 } actions })
        {
            return;
        }

        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).Enter())
        {
            foreach (var action in actions)
            {
                if (gui.Button(T(action.Label), id: $"inspector/asset/action/{action.Label}")
                    && (action.CanInvoke?.Invoke() ?? true))
                {
                    action.Invoke();
                }
            }
        }
    }

    // The imported skeleton of the one inspected model whose import settings these are.
    SkeletonAsset? ModelSkeleton(object importSettings) =>
        frameAssets is [var asset] && ReferenceEquals(asset.Target, importSettings)
            ? SkeletonAsset.Resolve(database, AssetIdFactory.Derive(asset.Metadata.Id, "skeleton"))
            : null;

    void PrepareAssetForm(Gui gui, AssetInspection inspection)
    {
        if (gui.Pass == Pass.Pass1Build && (!ReferenceEquals(builtFor, inspection)
            || !builtAssets.SequenceEqual(frameAssets)))
        {
            model = frameAssets.Any(item => item.Target is null || item.IsPayload != inspection.IsPayload)
                ? FormModel.Empty : InspectorForms.BuildForObjects(
                    [.. frameAssets.Select(item => item.Target!)], OnSelectedAssetEdited);
            builtFor = inspection;
            builtAssets = frameAssets;
            builtComponents = 0;
            assetDirty = false;
        }

    }

    void OnSelectedAssetEdited(object target)
    {
        foreach (var item in frameAssets.Where(item => ReferenceEquals(item.Target, target)))
        {
            OnAssetEdited(item);
        }
    }

    /// <summary>
    /// The inspected asset's identity as <c>Name (Type)</c>. For a single asset it is a link: a click asks the asset
    /// browser to show and select it, which brings it back when the inspector is locked on something else.
    /// </summary>
    void RenderAssetName(Gui gui, AssetInspection inspection)
    {
        var single = frameAssets.Count == 1;
        using (gui.Node(-1, Theme.Scale(24f), "inspector/asset/name").ExpandWidth()
                   .Padding(6, 2).Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
        {
            if (!single)
            {
                gui.DrawText(text.T("{0, plural, one {# Asset} other {# Assets}}", frameAssets.Count), Theme.Text(13),
                    Theme.Ink, centerInRect: false);
                return;
            }

            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            gui.CurrentNode.Cursor(PointerCursor.Hand);
            using (gui.Node(Theme.Scale(16f), Theme.Scale(16f), "inspector/asset/icon").Enter())
            {
                DrawKindIcon(gui, inspection, Theme.Text(13), hot ? 1f : 0.85f);
            }

            using (gui.Node().Expand().Enter())
            {
                gui.DrawText(AssetHeading(inspection, text), Theme.Text(13), hot ? Theme.AccentHover : Theme.Info,
                    centerInRect: false);
            }

            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick() && inspection.Metadata is { } metadata)
            {
                reveal.Reveal(metadata.Id);
            }
        }
    }

    /// <summary>Draws the same typed icon and tint used by the asset browser for the inspected asset.</summary>
    void DrawKindIcon(Gui gui, AssetInspection inspection, float size, float opacity)
    {
        var entry = new AssetEntry(inspection.AbsolutePath, false, inspection.Metadata, null);
        var presentation = types?.PresentationFor(entry);
        if (presentation is not null)
        {
            var icon = gui.ResolveIcon(presentation.Icon);
            if (icon is null && presentation.ImageData is { } encoded)
            {
                if (!presentationIcons.TryGetValue(presentation.Id, out icon)
                    && SKImage.FromEncodedData(encoded) is { } decoded)
                {
                    presentationIcons[presentation.Id] = icon = Icon.FromImage(decoded);
                }
            }
            if (icon is null && presentation.Glyph is { } glyph)
            {
                if (!presentationIcons.TryGetValue(glyph, out icon))
                {
                    presentationIcons[glyph] = icon = Icon.FromGlyph(glyph);
                }
            }
            var color = presentation.Color;
            gui.Icon(icon, size * 0.8f, GuiColor.FromArgb(color.A, color.R, color.G, color.B), opacity);
            return;
        }

        var iconId = types?.Resolve(inspection.AbsolutePath)?.DefaultIcon ?? Icons.AssetFile;
        gui.ThemedIcon(iconId, size * 0.8f, opacity);
    }

    /// <summary>
    /// The asset's file name followed by its kind in parentheses, the way Unity titles an inspected asset; the
    /// kind is the inspection's own title when there is no asset metadata behind it; <paramref name="translator"/>
    /// names it in the shell's language.
    /// </summary>
    internal static string AssetHeading(AssetInspection inspection, StudioLocalization? translator = null)
    {
        var kind = inspection.Metadata?.GetType().Name ?? inspection.Title;
        kind = kind.Length > "Asset".Length && kind.EndsWith("Asset", StringComparison.Ordinal) ? kind[..^"Asset".Length] : kind;
        return $"{Path.GetFileName(inspection.AbsolutePath)} ({translator?.T(kind) ?? kind})";
    }

    // The studio composes "{kind} Import Settings" and "{title} (read-only brick)"; they translate as templates.
    string AssetTitle(string title)
    {
        const string readOnly = " (read-only brick)";
        const string importSettings = " Import Settings";
        if (title.EndsWith(readOnly, StringComparison.Ordinal))
        {
            return text.T("{0} (read-only brick)", AssetTitle(title[..^readOnly.Length]));
        }

        return title.EndsWith(importSettings, StringComparison.Ordinal)
            ? text.T("{0} Import Settings", T(title[..^importSettings.Length]))
            : T(title);
    }

    void RenderAssetFields(Gui gui, AssetInspection inspection)
    {
        using (gui.Node(-1, Theme.Scale(22f), "inspector/asset/header").ExpandWidth()
                   .Padding(6, 0).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Panel, 3);
            }

            gui.DrawText(AssetTitle(inspection.Title), Theme.Text(12), Theme.Ink, centerInRect: false);
        }

        using (gui.Node(-1, -1, "inspector/asset/fields").ExpandWidth().Direction(Axis.Vertical)
                   .Padding(8, 2).Gap(2f).Enter())
        {
            gui.FormBody(model.Sections[0], "inspector/asset/body", FormContext);
        }
    }

    void ApplyAssetRequests()
    {
        if (applyRequested)
        {
            applyRequested = false;
            var applied = true;
            foreach (var item in frameAssets)
            {
                applied &= inspections.Apply(item);
            }

            if (applied)
            {
                assetDirty = false;
            }
        }

        if (revertRequested)
        {
            revertRequested = false;
            RevertAssetSelection();
        }
    }

    void RevertAssetSelection()
    {
        undo.Flush();
        var activePath = (frameTarget as AssetInspection)?.AbsolutePath;
        var refreshed = frameAssets.Select(item => inspections.Inspect(item.AbsolutePath))
            .OfType<AssetInspection>().ToArray();
        foreach (var inspection in refreshed)
        {
            undo.History.Remove(inspection.Metadata.Id);
        }
        var active = refreshed.FirstOrDefault(item => item.AbsolutePath == activePath);
        if (Locked)
        {
            lockedAssets = refreshed;
            lockedTarget = active ?? refreshed.FirstOrDefault();
        }
        else
        {
            inspector.SelectMany(refreshed, active);
        }
    }

    /// <summary>Apply writes the edit and reimports; revert re-reads what is on disk.</summary>
    void RenderAssetActions(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(28f), "inspector/asset/actions").ExpandWidth()
                   .Direction(Axis.Horizontal).Padding(8, 4).Gap(6f).Enter())
        {
            using (gui.Node().Expand().Enter()) { }

            if (TextButton(gui, T("Revert"), "inspector/asset/revert", assetDirty))
            {
                revertRequested = true;
            }

            if (TextButton(gui, T("Apply"), "inspector/asset/apply", assetDirty))
            {
                applyRequested = true;
            }
        }
    }

}
