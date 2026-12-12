namespace Turian.Tests;

/// <summary>Checks how the Game toolbar decides what fits and keeps every control inside it.</summary>
[Collection(SerialTests.Name)]
public sealed class GameHeaderTests
{
    static readonly GameToolbarWidths English = new(160, 70, 130, 60);

    // The same controls with longer labels, as a translation would measure.
    static readonly GameToolbarWidths Portuguese = new(160, 70, 150, 90);

    /// <summary>A wide toolbar gives the slider its natural width and keeps Stats.</summary>
    [Fact]
    public void WideToolbarKeepsEverything()
    {
        var plan = GameToolbarPlan.Compute(800, English);

        Assert.Equal(160f, plan.SliderWidth);
        Assert.True(plan.ShowStats);
    }

    /// <summary>A narrower toolbar shrinks the slider before anything else leaves.</summary>
    [Fact]
    public void NarrowerToolbarShrinksTheSlider()
    {
        var plan = GameToolbarPlan.Compute(300, English);

        Assert.Equal(300f - 130 - 60, plan.SliderWidth);
        Assert.True(plan.ShowStats);
    }

    /// <summary>Once the slider is at its minimum, Stats moves into the menu.</summary>
    [Theory]
    [InlineData(259f)]
    [InlineData(200f)]
    [InlineData(10f)]
    public void TooNarrowToolbarDropsStats(float available)
    {
        var plan = GameToolbarPlan.Compute(available, English);

        Assert.False(plan.ShowStats);
        Assert.InRange(plan.SliderWidth, 70f, 160f);
    }

    /// <summary>Stats leaves exactly when the slider would have to go below its minimum.</summary>
    [Fact]
    public void StatsLeavesAtTheSliderMinimum()
    {
        Assert.True(GameToolbarPlan.Compute(130 + 60 + 70, English).ShowStats);
        Assert.False(GameToolbarPlan.Compute(130 + 60 + 70 - 1, English).ShowStats);
    }

    /// <summary>Wider translated labels drop Stats at a width where the English toolbar still shows it.</summary>
    [Fact]
    public void TranslatedLabelsCollapseSooner()
    {
        const float available = 275f;

        Assert.True(GameToolbarPlan.Compute(available, English).ShowStats);
        Assert.False(GameToolbarPlan.Compute(available, Portuguese).ShowStats);
    }

    /// <summary>The trailing "Add Preset…" entry is reported as an add, never as a preset id.</summary>
    [Fact]
    public void AddEntryResolvesToNoPreset()
    {
        var presets = GameViewPresets.BuiltIn;

        Assert.Equal(presets[1].Id, GameViewPresetPicker.ResolvePreset(presets, 1, out var add));
        Assert.False(add);
        Assert.Null(GameViewPresetPicker.ResolvePreset(presets, presets.Count, out add));
        Assert.True(add);
        Assert.Null(GameViewPresetPicker.ResolvePreset(presets, presets.Count + 3, out add));
        Assert.False(add);
    }

    /// <summary>Dragging the slider stores its scale and leaves Fit to Screen.</summary>
    [Fact]
    public void DraggingTheScaleStoresItAndTurnsFitOff()
    {
        var settings = new GameViewSettings { Scale = 2f };

        settings.SetScale(0.37f);

        Assert.False(settings.FitToScreen);
        Assert.Equal(0.37f, settings.Scale, 0.001f);
        settings.SetScale(100f);
        Assert.Equal(GameViewLayout.MaxScale, settings.Scale, 0.001f);
    }

    /// <summary>Turning Fit off keeps the view where it is by storing the effective scale first.</summary>
    [Fact]
    public void TurningFitOffKeepsTheEffectiveScale()
    {
        var settings = new GameViewSettings { Scale = 2f };

        settings.SetFit(false, 0.37f);

        Assert.False(settings.FitToScreen);
        Assert.Equal(0.37f, settings.Scale, 0.001f);
        settings.SetFit(false, 1.5f);
        Assert.Equal(0.37f, settings.Scale, 0.001f);
        settings.SetFit(true, 1.5f);
        Assert.True(settings.FitToScreen);
        Assert.Equal(0.37f, settings.Scale, 0.001f);
    }

    /// <summary>The preset row of the settings page is a one-row dropdown editor, registered for the preset member.</summary>
    [Fact]
    public void PresetSettingsEditorIsRegisteredWithOneRow()
    {
        var picker = new GameViewPresetPicker(null, new StudioLocalization(), new ServiceCollection().BuildServiceProvider());
        var editors = new SettingsFieldEditors();

        new GameViewPresetFieldEditor(picker).Register(editors);

        var editor = editors.Find(GameViewSettings.PageId, nameof(GameViewSettings.PresetId));
        Assert.IsType<GameViewPresetFieldEditor>(editor);
        Assert.Equal(1f, editor.Rows);
        Assert.Null(editors.Find(GameViewSettings.PageId, nameof(GameViewSettings.Scale)));
    }

    /// <summary>The scale row of the settings page is a one-row slider editor over the scale range.</summary>
    [Fact]
    public void ScaleSettingsEditorIsRegisteredWithOneRow()
    {
        var editors = new SettingsFieldEditors();

        new GameViewScaleFieldEditor().Register(editors);

        var editor = editors.Find(GameViewSettings.PageId, nameof(GameViewSettings.Scale));
        Assert.IsType<GameViewScaleFieldEditor>(editor);
        Assert.Equal(1f, editor.Rows);
    }


    /// <summary>At the widths a real dock gives it, no toolbar control reaches past the toolbar.</summary>
    [Theory]
    [InlineData(900f)]
    [InlineData(430f)]
    [InlineData(300f)]
    public void NoToolbarControlExtendsPastTheToolbar(float available)
    {
        using var scene = Render(available, null);
        var bar = scene.Nodes.Single(node => node.Id == "game/toolbar").Rect;
        var overflowing = scene.Nodes.Where(node => IsControl(node) && node.Rect.X + node.Rect.W > bar.X + bar.W + 0.5f);
        Assert.Empty(overflowing.Select(node => node.Id));
        Assert.Contains(scene.Nodes, node => node.Id == "game/orientation");
        Assert.Contains(scene.Nodes, node => node.Id == "game/more");
    }

    /// <summary>A wide toolbar lays scale, Fit to Screen, orientation and Stats out left to right; the strip keeps only the menu button.</summary>
    [Fact]
    public void WideToolbarOrdersTheControls()
    {
        using var scene = Render(900f, "phone-notch");
        var xs = new[] { "game/scale", "game/fit", "game/orientation", "game/stats" }
            .Select(id => scene.Nodes.Single(node => node.Id == id).Rect.X).ToArray();

        Assert.Equal(xs.OrderBy(static x => x), xs);
        Assert.Single(scene.Nodes, static node => node.Id == "game/more");
        Assert.DoesNotContain(scene.Nodes, static node => node.Id is "game/playMode" or "game/rotate");
    }

    /// <summary>Narrowing the toolbar shrinks the slider first, then moves Stats out; Fit and orientation stay.</summary>
    [Fact]
    public void NarrowToolbarCollapsesInOrder()
    {
        using var wide = Render(900f, null);
        using var medium = Render(300f, null);
        using var tiny = Render(225f, null);

        Assert.True(Width(medium, "game/scale") < Width(wide, "game/scale"));
        Assert.Contains(medium.Nodes, static node => node.Id == "game/stats");
        Assert.DoesNotContain(tiny.Nodes, static node => node.Id == "game/stats");
        Assert.Contains(tiny.Nodes, static node => node.Id == "game/fit");
        Assert.Contains(tiny.Nodes, static node => node.Id == "game/orientation");

        static float Width(Scene scene, string id) => scene.Nodes.Single(node => node.Id == id).Rect.W;
    }

    /// <summary>The toolbar sits above the viewport, which gets only the panel area below it.</summary>
    [Fact]
    public void ViewportStartsBelowTheToolbar()
    {
        using var scene = Render(900f, "phone-notch");
        var bar = scene.Nodes.Single(node => node.Id == "game/toolbar").Rect;
        var body = scene.Nodes.Single(node => node.Id == "panel/body").Rect;

        Assert.Equal(body.Y, bar.Y, 0.5f);
        Assert.Contains(scene.Nodes, node => node.Rect.Y >= bar.Y + bar.H - 0.5f && node.Rect.H > 100f && node.Rect.W > 200f);
    }

    /// <summary>A preset name too wide for the dropdown is cut with an ellipsis so it fits; one that fits is left alone.</summary>
    [Fact]
    public void LongPresetNamesAreShortenedToFitTheDropdown()
    {
        using var scene = Render(900f, null);
        var gui = scene.Gui;
        var fitted = GameViewPresetPicker.FitLabel(gui, "A very long custom preset name for a foldable device", 80f);

        Assert.EndsWith("…", fitted, StringComparison.Ordinal);
        Assert.True(gui.MeasureTextWidth(fitted, gui.ControlStyle.FontSize) <= 80f);
        Assert.Equal("Free", GameViewPresetPicker.FitLabel(gui, "Free", 80f));
    }

    static bool IsControl(LayoutNode node) => node.Id is { } id && id.StartsWith("game/", StringComparison.Ordinal)
        && !id.Contains("/list", StringComparison.Ordinal);

    sealed class Scene(Gui gui, IEnumerable<LayoutNode> nodes, IDisposable[] owned) : IDisposable
    {
        public Gui Gui => gui;

        public IEnumerable<LayoutNode> Nodes => nodes;

        public void Dispose()
        {
            foreach (var item in owned)
            {
                item.Dispose();
            }
        }
    }

    static Scene Render(float available, string? presetId)
    {
        var database = new AssetDatabase();
        var tree = new SceneTreeController(new AssetManager(), new SettingsService(), null!,
            Substitute.For<IAssetLoader>(), Substitute.For<ISceneManager>(), database);
        var services = new ServiceCollection().AddSingleton(Substitute.For<IEditorSettings>())
            .BuildServiceProvider();
        var play = new PlayModeService(tree, database, services, NullLogger.Instance);
        var viewport = new GameViewport(null!, database, tree, play, NullLogger.Instance);
        var documents = new DocumentService();
        var playing = new PlayingDocument(play, documents);
        var tab = new SceneDocument(new AssetWrapper(new Prefab { Id = Guid.NewGuid(), RelativePath = "Assets/a.prefab" }));
        documents.Open(tab);
        var settings = new GameViewSettings();
        if (presetId is not null)
        {
            settings.PresetId = presetId;
        }

        var panel = new GamePanel(viewport, tab, playing, play, new StudioLocalization(), settings, null,
            services.GetRequiredService<IEditorSettings>());
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        var surface = SKSurface.Create(new SKImageInfo(1000, 400));
        var font = Font.FromFamilyName("sans-serif", 14);

        for (var frame = 0; frame < 4; frame++)
        {
            InspectorFormsRenderingTests.Frame(gui, surface, font, g =>
            {
                using (g.Node().Expand().Direction(Axis.Vertical).Enter())
                {
                    using (g.Node(60, 24, "panel/header").Direction(Axis.Horizontal).Enter())
                    {
                        panel.RenderHeader(g, new PanelHeaderContext("game", "game", g.CurrentNode.Rect, false, services));
                    }

                    using (g.Node(available, 150, "panel/body").Enter())
                    {
                        panel.Render(g);
                    }
                }
            });
        }

        return new Scene(gui, Nodes(gui.RootNode!).ToList(), [panel, playing, viewport, services, surface]);
    }

    static IEnumerable<LayoutNode> Nodes(LayoutNode node) =>
        new[] { node }.Concat(node.Children.SelectMany(Nodes));
}
