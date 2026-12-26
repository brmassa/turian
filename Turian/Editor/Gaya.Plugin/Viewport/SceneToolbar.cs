namespace Gaya.Plugin.Turian;

/// <summary>Groups Scene tools into compact buttons, menus and editable transform and camera popovers.</summary>
sealed class SceneToolbar(SceneViewport viewport, Action frameSelected)
{
    static ThemeTokens Theme => ThemeTokens.Current;
    static float Height => Theme.Scale(28f);

    string T(string source) => viewport.Text.T(source);

    bool transformMenu;
    bool viewMenu;
    bool snapOptions;
    bool cameraOptions;
    Vector2 transformAt;
    Vector2 viewAt;
    Vector2 optionsAt;
    bool frameOptionsOpen;
    bool frameCameraOptions;
    Vector2 frameOptionsAt;
    Rect toolbarBounds;

    /// <summary>Builds the toolbar and processes its actions in the render pass.</summary>
    public void Render(Gui gui)
    {
        using (gui.Node(-1, Height, "scene/toolbar").ExpandWidth().Direction(Axis.Horizontal)
                   .Padding(4f, 3f).Gap(3f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                toolbarBounds = gui.CurrentNode.Rect;
            }

            gui.DrawBackgroundRect(Theme.Chrome);
            Tools(gui);
            Divider(gui, "tools");
            if (IconButton(gui, Icons.SceneFrame, "frame", Hint(L("Frame selected"), "frameSelected")))
            {
                frameSelected();
            }

            if (IconButton(gui, Icons.SceneProjection, "projection", T("Toggle perspective / orthographic"),
                    viewport.IsOrthographic))
            {
                viewport.ToggleProjection();
            }

            Divider(gui, "view");
            Coordinates(gui);
            Snapping(gui);
            using (gui.Node().ExpandWidth().Enter()) { }
            MenuButton(gui, L("Transform"), ref transformMenu, ref transformAt);
            MenuButton(gui, L("View"), ref viewMenu, ref viewAt);
        }
        Menus(gui);
        Options(gui);
    }

    void Tools(Gui gui)
    {
        Tool(gui, TransformGizmoMode.Select, Icons.SceneSelect, L("Select"));
        Tool(gui, TransformGizmoMode.Translate, Icons.SceneMove, L("Move"));
        Tool(gui, TransformGizmoMode.Rotate, Icons.SceneRotate, L("Rotate"));
        Tool(gui, TransformGizmoMode.Scale, Icons.SceneScale, L("Scale"));
        Tool(gui, TransformGizmoMode.Combined, Icons.SceneTransform, L("All transforms"));
    }

    void Tool(Gui gui, TransformGizmoMode mode, string icon, string hint)
    {
        if (IconButton(gui, icon, mode.ToString(), Hint(hint, mode.ToString().ToLowerInvariant()),
                viewport.Gizmo.Mode == mode))
        {
            viewport.Gizmo.Mode = mode;
        }
    }

    string Hint(string text, string command)
    {
        var binding = viewport.Settings.Navigation?.DisplayFor("gaya.turian.viewport." + command) ?? string.Empty;
        var label = T(text);
        return binding.Length == 0 ? label : $"{label} ({binding})";
    }

    void Coordinates(Gui gui)
    {
        var center = viewport.Settings.Tools.CenterPivot;
        if (Button(gui, center ? T("Center") : T("Pivot"), "pivot", T("Switch selection centre / active object pivot"), width: 54f))
        {
            viewport.Settings.Tools.CenterPivot = !center;
            Changed("sceneTransform");
        }
        var world = viewport.Gizmo.Space == TransformGizmoSpace.World;
        if (Button(gui, world ? T("Global") : T("Local"), "space", T("Switch global / local axes"), width: 54f))
        {
            viewport.Gizmo.Space = world ? TransformGizmoSpace.Local : TransformGizmoSpace.World;
        }
    }

    void Snapping(Gui gui)
    {
        var settings = viewport.Settings.Tools;
        if (IconButton(gui, Icons.SceneSnap, "snap",
                Hint(L("Toggle grid snapping to the move, rotate and scale intervals"), "toggleSnapping"),
                settings.SnapEnabled))
        {
            settings.SnapEnabled = !settings.SnapEnabled;
            Changed("sceneTransform");
        }
        if (IconButton(gui, Icons.CaretDown, "snapOptions", T("Translation, rotation and scale snap intervals"),
                width: 18f))
        {
            OpenOptions(gui, camera: false);
        }
    }

    internal static void Divider(Gui gui, string id, string idPrefix = "scene/toolbar/")
    {
        using (gui.Node(1f, Theme.Scale(16f), idPrefix + "divider/" + id).Margin(5f, 0).Enter())
        {
            gui.DrawBackgroundRect(Theme.Border);
        }
    }

    static bool Button(Gui gui, string label, string id, string hint, bool selected = false, float width = 24f) =>
        Button(gui, label, null, id, hint, selected, width);

    static bool IconButton(Gui gui, string icon, string id, string hint, bool selected = false, float width = 24f) =>
        Button(gui, "", icon, id, hint, selected, width);

    /// <summary>
    /// A toolbar button: an icon or a label, accent-filled while selected, dimmed and inert while disabled. Other
    /// panels' toolbars share it, giving their own id prefix.
    /// </summary>
    internal static bool Button(Gui gui, string label, string? icon, string id, string hint, bool selected, float width,
        string? trailingIcon = null, bool enabled = true, string idPrefix = "scene/toolbar/")
    {
        using (gui.Node(Theme.Scale(width), Theme.Scale(22f), idPrefix + id).BlockInput()
                   .Direction(Axis.Horizontal).Gap(Theme.Scale(3f)).AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var inputPass = gui.Pass == Pass.Pass2Render;
            var hot = enabled && inputPass && gui.GetInteractable().OnHover();
            if (selected)
            {
                gui.DrawBackgroundRect(Theme.AccentFill, 3f);
            }
            else if (hot)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            var opacity = !enabled ? 0.35f : selected || hot ? 1f : 0.75f;
            if (icon is not null)
            {
                gui.ThemedIcon(icon, Theme.Text(13f), opacity);
            }
            else
            {
                using (gui.Node().Enter())
                {
                    gui.DrawText(label, Theme.Text(width > 30f ? 11f : 13f), selected ? Theme.Ink : Theme.InkDim);
                }

                if (trailingIcon is not null)
                {
                    gui.ThemedIcon(trailingIcon, Theme.Text(9f), opacity);
                }
            }
            gui.Tooltip(gui.CurrentNode, hint);
            return hot && gui.GetInteractable().OnClick();
        }
    }

    void MenuButton(Gui gui, string title, ref bool open, ref Vector2 position)
    {
        var label = T(title);
        if (!Button(gui, label, null, title, viewport.Text.T("{0} options", label), false, label.Length * 7f + 24f,
                Icons.CaretDown))
        {
            return;
        }

        open = !open;
        position = new Vector2(gui.CurrentNode.Rect.BottomRight.X - Theme.Scale(210f), gui.CurrentNode.Rect.BottomRight.Y);
        if (title == "Transform")
        {
            viewMenu = false;
        }
        else
        {
            transformMenu = false;
        }
    }

    void Menus(Gui gui)
    {
        gui.CascadeMenu(ref transformMenu, transformAt, menu => menu
            .CheckItem(T("Local axes"), () => viewport.Gizmo.Space == TransformGizmoSpace.Local,
                value => viewport.Gizmo.Space = value ? TransformGizmoSpace.Local : TransformGizmoSpace.World)
            .CheckItem(T("Snapping"), () => viewport.Settings.Tools.SnapEnabled,
                value => SetSnapEnabled(value))
            .CheckItem(T("Surface snapping"), () => viewport.Settings.Tools.SurfaceSnap,
                value => SetSurface(settings => settings.SurfaceSnap = value))
            .CheckItem(T("Align to surface"), () => viewport.Settings.Tools.AlignToSurface,
                value => SetSurface(settings => settings.AlignToSurface = value))
            .CheckItem(T("Parent to surface"), () => viewport.Settings.Tools.ParentToSurface,
                value => SetSurface(settings => settings.ParentToSurface = value))
            .Separator()
            .Item(T("Snap options…"), () => OpenOptions(gui, camera: false))
            .Item(T("Reset snap intervals"), ResetSnapping));
        gui.CascadeMenu(ref viewMenu, viewAt, menu => BuildViewMenu(menu, gui));
    }

    void BuildViewMenu(FlyoutBuilder menu, Gui gui)
    {
        menu
            .Item(T("Frame selected"), frameSelected, viewport.Settings.Navigation?.DisplayFor("gaya.turian.viewport.frameSelected") ?? "")
            .CheckItem(T("Orthographic"), () => viewport.IsOrthographic, _ => viewport.ToggleProjection())
            .Separator();
        VisibilityItems(menu);
        menu.Submenu(T("Visible layers"), sub => LayerItems(sub, visibility: true));
        menu.Submenu(T("Locked layers"), sub => LayerItems(sub, visibility: false));
        menu.Separator().Item(T("Camera options…"), () => OpenOptions(gui, camera: true));
        menu.Submenu(T("Debug view"), DebugViewItems);
    }

    void DebugViewItems(FlyoutBuilder menu)
    {
        foreach (var view in Enum.GetValues<LightingDebugView>())
        {
            menu.CheckItem(T(StudioEnumText.Name(view)), () => viewport.DebugView == view,
                _ => viewport.DebugView = view);
        }
    }

    void LayerItems(FlyoutBuilder menu, bool visibility)
    {
        var view = viewport.Settings.View;
        foreach (var slot in viewport.RenderLayers.OrderBy(slot => slot.Index))
        {
            if ((uint)slot.Index >= 32)
            {
                continue;
            }

            var index = slot.Index;
            menu.CheckItem($"{index}: {slot.Name}",
                () => (visibility ? view.VisibleLayers : view.LockedLayers).Contains(index), value =>
                {
                    if (visibility)
                    {
                        view.SetVisible(index, value);
                    }
                    else
                    {
                        view.SetLocked(index, value);
                    }

                    Changed("sceneViewer");
                });
        }
    }

    void VisibilityItems(FlyoutBuilder menu)
    {
        menu
            .CheckItem(T("Show grid"), () => viewport.Settings.Grid.Visible, value =>
            {
                viewport.Settings.Grid.Visible = value;
                Changed("sceneGrid");
            })
            .CheckItem(T("Show gizmos"), () => viewport.Settings.Gizmos.Visible, value =>
            {
                viewport.Settings.Gizmos.Visible = value;
                Changed("sceneGizmos");
            })
            .CheckItem(T("Show orientation"), () => viewport.Settings.Gizmos.ShowOrientation,
                value =>
                {
                    viewport.Settings.Gizmos.ShowOrientation = value;
                    Changed("sceneGizmos");
                })
            .CheckItem(T("Show screen overlay"), () => viewport.Settings.Gizmos.ShowOverlay, value =>
            {
                viewport.Settings.Gizmos.ShowOverlay = value;
                Changed("sceneGizmos");
            });
    }

    void ResetSnapping()
    {
        var settings = viewport.Settings.Tools;
        settings.TranslationSnap = 1f;
        settings.RotationSnap = 15f;
        settings.ScaleSnap = 0.1f;
        Changed("sceneTransform");
    }

    void SetSurface(Action<SceneToolSettings> change)
    {
        change(viewport.Settings.Tools);
        Changed("sceneTransform");
    }

    void SetSnapEnabled(bool value)
    {
        viewport.Settings.Tools.SnapEnabled = value;
        Changed("sceneTransform");
    }

    void Changed(string page) => viewport.Settings.NotifyChanged("gaya.turian." + page);

    void OpenOptions(Gui gui, bool camera)
    {
        snapOptions = !camera;
        cameraOptions = camera;
        var rect = toolbarBounds;
        optionsAt = new Vector2(Math.Clamp(gui.Input.MousePosition.X, rect.X,
            Math.Max(rect.X, rect.BottomRight.X - Theme.Scale(250f))), rect.BottomRight.Y + 2f);
        transformMenu = viewMenu = false;
    }

    void Options(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            frameOptionsOpen = snapOptions || cameraOptions;
            frameCameraOptions = cameraOptions;
            frameOptionsAt = optionsAt;
        }
        if (!frameOptionsOpen)
        {
            return;
        }

        var camera = frameCameraOptions;
        using (gui.Node(Theme.Scale(250f), Theme.Scale(camera ? 216f : 221f), "scene/options")
                   .AbsoluteScreen(frameOptionsAt.X, frameOptionsAt.Y).BlockInput().Direction(Axis.Vertical)
                   .Padding(10f).Gap(5f).Enter())
        {
            gui.SetZIndex(9500);
            gui.DrawBackgroundRect(Theme.Panel, 4f);
            gui.DrawRectBorder(gui.CurrentNode.Rect, Theme.Border);
            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Enter())
            {
                using (gui.Node().ExpandWidth().Enter())
                {
                    gui.DrawText(camera ? T("Camera") : T("Snapping"), Theme.Text(12), Theme.Ink);
                }

                if (IconButton(gui, Icons.Close, "closeOptions", T("Close options"), width: 18f))
                {
                    snapOptions = cameraOptions = false;
                }
            }
            if (camera)
            {
                CameraFields(gui);
            }
            else
            {
                SnapFields(gui);
            }

            DismissOptions(gui);
        }
    }

    void CameraFields(Gui gui)
    {
        var settings = viewport.Settings;
        Field(gui, T("Field of view (°)"), "fov", settings.FieldOfView, value => settings.FieldOfView = Math.Clamp(value, 1, 120));
        Field(gui, T("Near clip"), "near", settings.NearClip, value => settings.NearClip = Math.Max(0.001f, value));
        Field(gui, T("Far clip"), "far", settings.FarClip, value => settings.FarClip = Math.Max(settings.NearClip + 0.01f, value));
        Field(gui, T("Move speed"), "speed", settings.MoveSpeed, value => settings.MoveSpeed = Math.Clamp(value, 0.1f, 100));
        Field(gui, T("Look sensitivity"), "look", settings.LookSensitivity,
            value => settings.LookSensitivity = Math.Clamp(value, 0.0005f, 0.05f));
    }

    void SnapFields(Gui gui)
    {
        var settings = viewport.Settings.Tools;
        Field(gui, T("Move (units)"), "move", settings.TranslationSnap, value => settings.TranslationSnap = Math.Max(0, value));
        Field(gui, T("Rotate (°)"), "rotate", settings.RotationSnap, value => settings.RotationSnap = Math.Max(0, value));
        Field(gui, T("Scale"), "scale", settings.ScaleSnap, value => settings.ScaleSnap = Math.Max(0, value));
        Check(gui, T("Surface snapping"), "surface", settings.SurfaceSnap, value => settings.SurfaceSnap = value);
        Check(gui, T("Align to surface"), "align", settings.AlignToSurface, value => settings.AlignToSurface = value);
        Check(gui, T("Parent to surface"), "parent", settings.ParentToSurface, value => settings.ParentToSurface = value);
    }

    void Check(Gui gui, string label, string id, bool value, Action<bool> change)
    {
        using (gui.Node(-1, Theme.Scale(24f), "scene/options/" + id).ExpandWidth().Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Enter())
        {
            var edited = value;
            gui.Checkbox(ref edited, label, id: "scene/options/check/" + id);
            if (gui.Pass == Pass.Pass2Render && edited != value)
            {
                change(edited);
                viewport.Settings.NotifyChanged("gaya.turian.sceneTransform");
            }
        }
    }

    void Field(Gui gui, string label, string id, float value, Action<float> change)
    {
        using (gui.Node(-1, Theme.Scale(24f), "scene/options/" + id).ExpandWidth()
                   .Direction(Axis.Horizontal).AlignContentY(0.5f).Enter())
        {
            using (gui.Node().ExpandWidth().Enter())
            {
                gui.DrawText(label, Theme.Text(11), Theme.InkDim);
            }

            var text = value.ToString("0.####", CultureInfo.InvariantCulture);
            string edited;
            using (gui.Node(Theme.Scale(80f), Theme.Scale(22f), "scene/options/value/" + id).Enter())
            {
                edited = text;
                gui.TextInput(ref edited, id: "scene/options/input/" + id).Width(Theme.Scale(80f)).Height(Theme.Scale(22f)).Padding(4).AlignContentX(1f);
            }

            if (gui.Pass == Pass.Pass2Render && edited != text
                && float.TryParse(edited, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && float.IsFinite(parsed))
            {
                change(parsed);
                viewport.Settings.NotifyChanged(frameCameraOptions ? "gaya.turian.editorCamera" : "gaya.turian.sceneTransform");
            }
        }
    }

    void DismissOptions(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.Escape)
            || gui.Input.IsMouseButtonPressed(MouseButton.Left) && !gui.CurrentNode.Rect.Contains(gui.Input.MousePosition))
        {
            snapOptions = cameraOptions = false;
        }
    }
}
