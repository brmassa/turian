namespace Gaya.Plugin.Turian;

sealed partial class AssetBrowserPanel
{
    const string detailsId = "assets/details";

    void Details(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            PrepareDetails();
        }

        if (gui.Pass == Pass.Pass2Render) { SyncDetailsSelectionFromTree(); }

        var selectionVersion = detailsState.Selection.Version;
        var table = gui.Table(detailsState, detailsSource, detailsColumns, detailsOptions, id: detailsId);
        if (gui.Pass == Pass.Pass2Render)
        {
            if (table.Changed && selectionVersion != detailsState.Selection.Version)
            {
                var current = detailsState.Selection.Current?.Key;
                state.SetSelection(detailsState.Selection.ToArray().Select(static identity => identity.Key), current);
                lastTreeSelection = state.SelectedIds;
                lastTreeActive = state.SelectedId;
            }

            PersistDetailsTableIfChanged();
            if (byPath.GetValueOrDefault(navigation.Current ?? "") is { } folder)
            {
                GridDropTarget(gui, folder, "assets/details/drop");
            }
        }
    }

    void PrepareDetails()
    {
        if (detailsDirty)
        {
            var folder = navigation.Current ?? settings.Settings!.AssetsAbsoluteDir;
            var visible = VisibleEntries(folder);
            detailsRows = [.. visible.Select(CreateDetailsRow)];
            detailsPaths = detailsRows.Select(static row => row.Entry.AbsolutePath).ToHashSet(StringComparer.Ordinal);
            detailsSource.Replace(detailsRows);
            detailsProjectionDirty = true;
            detailsDirty = false;
        }

        if (!detailsRestored)
        {
            if (browserSettings.DetailsTable is { } saved)
            {
                detailsState.Restore(AssetBrowserDetailsTable.RestoreSnapshot(saved), detailsColumns, detailsSource);
            }

            detailsColumnVersion = detailsState.Columns.Version;
            detailsSortVersion = detailsState.Sort.Version;
            detailsRestored = true;
        }
    }

    AssetBrowserTableRow CreateDetailsRow(AssetEntry entry)
    {
        var type = entry.IsDirectory ? AssetQuery.FolderType : types.Resolve(entry.AbsolutePath)?.Id ?? AssetQuery.OtherType;
        return new AssetBrowserTableRow(entry, DisplayName(entry.AbsolutePath), TypeName(type),
            () => DetailsMetadata(entry));
    }

    (long? Size, long? Modified) DetailsMetadata(AssetEntry entry)
    {
        if (fileDetails.TryGetValue(entry.AbsolutePath, out var metadata))
        {
            return metadata;
        }

        try
        {
            metadata = entry.IsDirectory
                ? (null, Directory.GetLastWriteTimeUtc(entry.AbsolutePath).Ticks)
                : FileDetails(entry.AbsolutePath);
        }
        catch (IOException)
        {
            metadata = default;
        }
        catch (UnauthorizedAccessException)
        {
            metadata = default;
        }

        fileDetails[entry.AbsolutePath] = metadata;
        return metadata;
    }

    static (long? Size, long? Modified) FileDetails(string path)
    {
        var file = new FileInfo(path);
        return (file.Length, file.LastWriteTimeUtc.Ticks);
    }

    void SyncDetailsSelectionFromTree()
    {
        if (!detailsProjectionDirty && state.SelectedId == lastTreeActive
            && ReferenceEquals(state.SelectedIds, lastTreeSelection))
        {
            return;
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in state.SelectedIds)
        {
            if (detailsPaths.Contains(path)) { selected.Add(path); }
        }

        var current = detailsState.Selection.ToArray().Select(static identity => identity.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (!selected.SetEquals(current))
        {
            detailsState.Selection.Set(selected.Select(static path => new RowIdentity(path)));
        }

        lastTreeSelection = state.SelectedIds;
        lastTreeActive = state.SelectedId;
        detailsProjectionDirty = false;
    }

    internal void RenderDetailsNameCell(Gui gui, AssetBrowserTableRow row)
    {
        var entry = row.Entry;
        TrackFileDropFolder(gui, entry);
        if (state.EditingId == entry.AbsolutePath)
        {
            var editingText = state.EditingText;
            gui.TextInput(ref editingText, id: "assets/details/rename/" + entry.AbsolutePath,
                grabFocus: renameFocusRequested).ExpandWidth().Height(ThemeTokens.Current.Scale(22));
            state.EditingText = editingText;
            if (gui.Pass == Pass.Pass2Render)
            {
                renameFocusRequested = false;
                if (gui.Input.IsKeyPressed(KeyboardKey.Escape))
                {
                    state.CancelRename();
                }
                else if (gui.Input.IsEnterPressed()
                         || gui.Input.IsKeyPressed(KeyboardKey.Tab))
                {
                    Rename(new TreeItem(entry.AbsolutePath, "", 0, Tag: entry), state.EditingText);
                    state.CancelRename();
                    if (!gui.Input.IsKeyPressed(KeyboardKey.Tab)) { gui.RequestFocus(detailsId); }
                }
            }

            return;
        }

        var size = Math.Max(1f, ThemeTokens.Current.Scale(ThemeTokens.Current.RowHeight) - 4f);
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f)
                   .Enter())
        {
            using (gui.Node(size, size, "assets/details/icon/" + entry.AbsolutePath)
                       .AlignContent(0.5f, 0.5f).Enter())
            {
                DrawPreview(gui, entry, false, size);
            }

            using (gui.Node().Expand().Enter())
            {
                gui.ClipContent();
                gui.DrawText(row.Name, ThemeTokens.Current.Text(11), ThemeTokens.Current.Ink, centerInRect: false);
            }
        }
    }

    internal void TrackDetailsRow(Gui gui, AssetEntry entry, string columnId)
    {
        if (!IsDetailsDragColumn(columnId)) { return; }

        TrackFileDropFolder(gui, entry);
        if (entry.IsDirectory) { GridDropTarget(gui, entry, "assets/details/drop/" + entry.AbsolutePath); }
        if (gui.Pass != Pass.Pass2Render || !gui.GetInteractable().OnHover()) { return; }

        if (detailsDragSelectionVersion != detailsState.Selection.Version)
        {
            detailsDragSelectionVersion = detailsState.Selection.Version;
            var selected = new List<AssetEntry>();
            foreach (var identity in detailsState.Selection.ToArray())
            {
                if (byPath.TryGetValue(identity.Key, out var selectedEntry)) { selected.Add(selectedEntry); }
            }

            detailsDragSelection = [.. selected];
        }

        var payload = AssetDragPayloads.Create(entry, detailsDragSelection, FrameAssemblies);
        gui.DragSource("assets/drag/" + entry.AbsolutePath, payload, keyboard: false);
    }

    bool IsDetailsDragColumn(string columnId)
    {
        if (detailsState.Columns.IsVisible(detailsColumns[0])) { return columnId == detailsColumns[0].Id; }
        return detailsColumns.FirstOrDefault(detailsState.Columns.IsVisible)?.Id == columnId;
    }

    internal void BuildDetailsContextMenu(ContextMenuBuilder menu, AssetEntry entry)
    {
        if (!state.SelectedIds.Contains(entry.AbsolutePath))
        {
            state.SetSelection([entry.AbsolutePath], entry.AbsolutePath);
        }

        var selection = SelectedEntries;
        var destination = entries.FirstOrDefault(candidate => candidate.AbsolutePath == DirectoryFor(entry));
        var rules = AssetContextMenu.Rules(selection, destination, CanPaste,
            path => importer?.ImporterFor(path) is not null);

        menu.Item(selection.Count > 1 ? T("Open all selected") : T("Open"), () =>
        {
            foreach (var selected in SelectedEntries) { Activate(selected); }
        }, rules.HasSelection);
        menu.Item(T("Open externally"), () =>
        {
            foreach (var selected in SelectedEntries) { opener.OpenExternally(selected.AbsolutePath); }
        }, rules.CanOpen);
        menu.Item(T("Rename"), () => BeginRename(entry), rules.CanRename);
        menu.Item(T("Delete"), DeleteSelected, rules.Writable);
        menu.Item(T("Duplicate"), DuplicateSelected, rules.Writable);
        menu.Separator();
        menu.Item(T("Cut"), CutSelected, rules.Writable);
        menu.Item(T("Copy"), CopySelected, rules.HasSelection);
        menu.Item(T("Paste"), () => PasteSelection(entry), rules.CanPaste);
        menu.Item(T("Select all"), SelectAll);
        menu.Separator();
        menu.Item(T("Copy Path"), () => CopySelectedPath(relative: false), rules.HasSelection);
        menu.Item(T("Copy Relative Path"), () => CopySelectedPath(relative: true), rules.HasSelection);
        var allFavorite = selection.Count > 0 && selection.All(selected => favorites!.Paths.Contains(selected.AbsolutePath));
        menu.Item(allFavorite ? T("Remove Favorite") : T("Add Favorite"), () => SetFavorites(selection, !allFavorite),
            rules.HasSelection);
        menu.Item(T("More…"), () =>
        {
            menuEntry = entry;
            menuAt = pointer;
            menuOpen = true;
        });
    }

    void PersistDetailsTableIfChanged()
    {
        if (detailsColumnVersion == detailsState.Columns.Version && detailsSortVersion == detailsState.Sort.Version)
        {
            return;
        }

        detailsColumnVersion = detailsState.Columns.Version;
        detailsSortVersion = detailsState.Sort.Version;
        browserSettings.DetailsTable = AssetBrowserDetailsTable.SaveSnapshot(detailsState.Save());
        editorSettings.NotifyChanged(AssetBrowserSettings.PageId);
    }
}
