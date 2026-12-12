namespace Gaya.Plugin.Turian;

/// <summary>The measured widths of the Game toolbar's controls, in pixels.</summary>
/// <param name="Slider">The scale slider at its natural width.</param>
/// <param name="SliderMin">The narrowest the scale slider may shrink to.</param>
/// <param name="Others">Everything that is always shown: padding, gaps, Fit to Screen and the orientation button.</param>
/// <param name="Stats">The divider and the Stats toggle.</param>
readonly record struct GameToolbarWidths(float Slider, float SliderMin, float Others, float Stats);

/// <summary>
/// What the Game toolbar draws for the width it has: the scale slider shrinks down to its minimum first, then the
/// Stats toggle moves into the "…" menu.
/// </summary>
/// <param name="SliderWidth">The width given to the scale slider.</param>
/// <param name="ShowStats">Whether the Stats toggle sits in the toolbar; otherwise the menu holds it.</param>
readonly record struct GameToolbarPlan(float SliderWidth, bool ShowStats)
{
    /// <summary>Decides the layout for the width the toolbar has.</summary>
    /// <param name="available">The toolbar's width; infinity lays everything out at natural size.</param>
    /// <param name="w">The measured control widths.</param>
    public static GameToolbarPlan Compute(float available, GameToolbarWidths w)
    {
        var shrunk = available - w.Others - w.Stats;
        if (shrunk >= w.SliderMin)
        {
            return new GameToolbarPlan(Math.Min(w.Slider, shrunk), true);
        }

        // shortcut: below Others + SliderMin the toolbar clips what does not fit; a dock group that narrow is unusable.
        return new GameToolbarPlan(Math.Clamp(available - w.Others, w.SliderMin, w.Slider), false);
    }
}

/// <summary>
/// The Game panel's toolbar, laid out like the Scene toolbar: the scale slider, the Fit to Screen toggle and the
/// orientation button on the left, the Stats toggle on the right. Nothing is drawn outside it.
/// </summary>
/// <param name="viewport">The viewport whose effective scale and statistics the toolbar shows and toggles.</param>
/// <param name="localization">Translates the labels and tooltips.</param>
/// <param name="settings">The Game view settings; without them only Stats is shown.</param>
/// <param name="catalog">The preset list the orientation button looks the preset up in; null uses the built-ins.</param>
/// <param name="changed">Reports a settings edit so the Settings page and storage follow.</param>
sealed class GameToolbar(GameViewport viewport, StudioLocalization localization, GameViewSettings? settings,
    GameViewPresetCatalog? catalog, Action changed)
{
    // The toolbar's width from the last render pass; the next build pass lays out from it so both passes agree.
    float width = float.PositiveInfinity;

    /// <summary>Whether the Stats toggle did not fit, so the "…" menu holds it instead.</summary>
    public bool StatsInMenu { get; private set; }

    /// <summary>Builds the toolbar and handles its input in the render pass.</summary>
    public void Render(Gui gui)
    {
        var theme = ThemeTokens.Current;
        var plan = GameToolbarPlan.Compute(width - theme.Scale(8f), Measure(gui, theme));
        StatsInMenu = !plan.ShowStats;
        var edited = false;
        using (gui.Node(-1, theme.Scale(28f), "game/toolbar").ExpandWidth().Direction(Axis.Horizontal)
                   .Padding(4f, 3f).Gap(3f).AlignContentY(0.5f).Enter())
        {
            gui.ClipContent();
            if (gui.Pass == Pass.Pass2Render)
            {
                width = gui.CurrentNode.Rect.W;
            }

            gui.DrawBackgroundRect(theme.Chrome);
            if (settings is not null)
            {
                edited |= Controls(gui, theme, settings, plan);
            }

            if (plan.ShowStats)
            {
                SceneToolbar.Divider(gui, "stats", "game/");
                using (gui.Node().ExpandWidth().Enter()) { }
                if (SceneToolbar.Button(gui, localization.T("Stats"), null, "stats",
                        localization.T("Show render statistics."), viewport.ShowStatistics, StatsUnscaled(gui, theme),
                        idPrefix: "game/"))
                {
                    viewport.ShowStatistics = !viewport.ShowStatistics;
                }
            }
        }

        if (edited)
        {
            changed();
        }
    }

    // A label button is as wide as its text plus padding, in the unscaled units the shared button takes.
    float LabelUnscaled(Gui gui, ThemeTokens theme, string label) =>
        (gui.MeasureTextWidth(label, theme.Text(11f)) / theme.Scale(1f)) + 16f;

    float StatsUnscaled(Gui gui, ThemeTokens theme) => LabelUnscaled(gui, theme, localization.T("Stats"));

    GameToolbarWidths Measure(Gui gui, ThemeTokens theme)
    {
        var fit = settings is null ? 0f : theme.Scale(LabelUnscaled(gui, theme, localization.T("Fit to Screen")) + 3f);
        var orientation = settings is null ? 0f : theme.Scale(27f);
        var stats = theme.Scale(StatsUnscaled(gui, theme) + 14f);
        return new GameToolbarWidths(theme.Scale(settings is null ? 0f : 160f), theme.Scale(settings is null ? 0f : 70f),
            fit + orientation + theme.Scale(20f), stats);
    }

    bool Controls(Gui gui, ThemeTokens theme, GameViewSettings current, GameToolbarPlan plan)
    {
        var edited = false;
        using (gui.Node(plan.SliderWidth, theme.Scale(22f), "game/scale").AlignContentY(0.5f).Enter())
        {
            edited |= ScaleSlider(gui, "game/scale/slider", current, theme);
        }

        var fit = localization.T("Fit to Screen");
        if (SceneToolbar.Button(gui, fit, null, "fit", localization.T("Scale the view to fill the panel."),
                current.FitToScreen, LabelUnscaled(gui, theme, fit), idPrefix: "game/"))
        {
            current.SetFit(!current.FitToScreen, viewport.DisplayScale);
            edited = true;
        }

        var preset = CurrentPreset(current);
        var enabled = GameViewLayout.CanRotate(preset);
        if (SceneToolbar.Button(gui, "", Icons.Orientation, "orientation",
                OrientationTooltip(preset, current.Orientation, enabled), false, 24f, enabled: enabled,
                idPrefix: "game/"))
        {
            current.Orientation = GameViewLayout.NextOrientation(preset, current.Orientation);
            edited = true;
        }

        return edited;
    }

    /// <summary>The preset the settings select.</summary>
    GameViewPreset CurrentPreset(GameViewSettings current) =>
        catalog?.Find(current.PresetId) ?? GameViewPresets.Find(current.PresetId);

    /// <summary>The orientation tooltip: the current orientation, then how the button turns it.</summary>
    string OrientationTooltip(GameViewPreset preset, GameViewOrientation orientation, bool enabled) =>
        !enabled
            ? localization.T("This preset has no orientation.")
            : localization.T("Orientation: {0}", localization.T(GameViewLayout.OrientationName(preset, orientation)))
              + "\n" + localization.T("Click to rotate clockwise");

    /// <summary>
    /// A slider over the effective scale, which is the fitted one while Fit to Screen is on. Dragging it stores the
    /// scale and turns Fit to Screen off.
    /// </summary>
    bool ScaleSlider(Gui gui, string id, GameViewSettings current, ThemeTokens theme)
    {
        var scale = viewport.DisplayScale;
        var slider = gui.Slider(ref scale, GameViewLayout.MinScale, GameViewLayout.MaxScale, 0f, showValue: true,
            id: id);
        slider.Width(Size.Expand()).Height(theme.Scale(20f));
        if (!slider.Changed)
        {
            return false;
        }

        current.SetScale(scale);
        return true;
    }
}
