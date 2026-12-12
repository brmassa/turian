namespace Gaya.Tests;

/// <summary>
/// The Settings panel is the host's own: a Gaya application with no plugin at all offers it, and it draws and edits
/// settings pages with the shared form renderer.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class SettingsPanelTests
{
    [UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
    [EditorSetting("Audio", Id = "sample", Order = -1)]
    class SamplePage
    {
        [EditorSetting("Output Level", Description = "Playback loudness.")]
        public int Volume { get; set; } = 3;
        public bool Muted { get; set; }
    }

    [EditorSetting("Scene Viewer", Id = "root", Order = -10)]
    sealed class RootPage : SamplePage;

    [EditorSetting("Scene Viewer/Gizmos", Id = "gizmos")]
    sealed class GizmosPage : SamplePage;

    [EditorSetting("Scene Viewer/Gizmos/Colors", Id = "nested")]
    sealed class ColorsPage : SamplePage;

    [EditorSetting("Scene Viewer/Grid", Id = "grid")]
    sealed class GridPage : SamplePage;

    /// <summary>With no plugin loaded, the host contributes the panel, its Edit entry and its shortcut.</summary>
    [Fact]
    public void HostContributesSettingsWithoutPlugins()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);

        Assert.Empty(app.LoadedPluginIds);
        Assert.Contains(app.Panels.All, static panel => panel.Id == ShellPanels.Settings);
        Assert.NotNull(app.Commands.Find(ShellCommands.Settings));
        Assert.Contains(app.Menus.ItemsFor(MenuIds.Edit), static item => item.CommandId == ShellCommands.Settings);
        Assert.NotEmpty(app.Shortcuts.DisplayFor(ShellCommands.Settings));
    }

    /// <summary>
    /// Without any localization registered, a page draws untranslated and an edit through its form reaches the
    /// page object and marks the settings changed.
    /// </summary>
    [Fact]
    public void PageDrawsAndEditsWithoutLocalization()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        var page = new SamplePage();
        app.Settings.Register(page);
        var changes = 0;
        app.Settings.Changed += () => changes++;
        var panel = app.Panels.All.Single(p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1, -1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);

        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);

        var muted = Find(gui.RootNode!, "settings/sample/field1/editor");
        Assert.NotNull(Find(gui.RootNode!, "settings/sample/field0/editor"));
        Assert.NotNull(muted);

        input.MousePosition.Returns(new Vector2(muted.Rect.X + 6, muted.Rect.Y + muted.Rect.H / 2));
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);

        Assert.True(page.Muted);
        Assert.True(changes > 0);
    }

    sealed class TallEditor(float rows) : ISettingsFieldEditor
    {
        public float Rows => rows;

        public void Draw(Gui gui, SettingsFieldContext field) { }
    }

    sealed class DefaultEditor : ISettingsFieldEditor
    {
        public void Draw(Gui gui, SettingsFieldContext field) { }
    }

    /// <summary>A custom editor's row is as tall as its Rows says, and eight rows when it does not say.</summary>
    [Fact]
    public void CustomEditorRowFollowsItsRows()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        app.Settings.Register(new SamplePage());
        var editors = app.Services.GetRequiredService<ISettingsFieldEditors>();
        editors.Register("sample", nameof(SamplePage.Volume), new TallEditor(1f));
        editors.Register("sample", nameof(SamplePage.Muted), new DefaultEditor());
        var panel = app.Panels.All.Single(static p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1, -1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);

        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);

        var one = Find(gui.RootNode!, "settings/sample/field0")!.Rect.H;
        var eight = Find(gui.RootNode!, "settings/sample/field1")!.Rect.H;
        Assert.True(one > 0f);
        Assert.Equal(one * 8f, eight, 0.5f);
    }

    /// <summary>Root options remain reachable beside nested sections, with only categories in the left list.</summary>
    [Fact]
    public void TopLevelCategoryShowsRootAndNestedPages()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        app.Settings.Register(new RootPage());
        app.Settings.Register(new GizmosPage());
        app.Settings.Register(new ColorsPage());
        app.Settings.Register(new GridPage());
        var panel = app.Panels.All.Single(p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(1000, 1600));
        var font = Font.FromFamilyName("sans-serif", 14);
        void Frame() => WorkbenchFrame.Render(gui, surface, font, panel.Render);
        Frame();
        Frame();
        foreach (var id in new[] { "root", "gizmos", "nested", "grid" })
        {
            Assert.NotNull(Find(gui.RootNode!, $"settings/{id}/field0/editor"));
        }

        foreach (var path in new[] { "Scene Viewer", "Scene Viewer/Gizmos", "Scene Viewer/Gizmos/Colors", "Scene Viewer/Grid" })
        {
            Assert.NotNull(Find(gui.RootNode!, "settings/heading/" + path));
        }

        var rows = (IReadOnlyList<TreeItem>)panel.GetType().GetMethod("Rows", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(panel, [app.Settings.Pages])!;
        Assert.Single(rows, row => row.Id == "Scene Viewer");
        Assert.All(rows, row => { Assert.Equal(0, row.Depth); Assert.False(row.HasChildren); });
        var select = panel.GetType().GetMethod("OnCategoryClick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        select.Invoke(panel, [new TreeViewEvent(rows.Single(row => row.Id == "Appearance"), GMouseButton.Left, 1)]);
        Frame();
        Assert.Null(Find(gui.RootNode!, "settings/root/field0/editor"));
        Assert.NotNull(Find(gui.RootNode!, "settings/heading/Appearance"));
        select.Invoke(panel, [new TreeViewEvent(rows.Single(row => row.Id == "Scene Viewer"), GMouseButton.Left, 1)]);
        Frame();
        Assert.NotNull(Find(gui.RootNode!, "settings/root/field0/editor"));
    }

    [UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
    [EditorSetting("Game", Id = "throwing", Order = -20)]
    sealed class ThrowingGetterPage
    {
        public int Fine { get; set; } = 1;
        public int Broken { get => throw new InvalidOperationException("engine state is not there"); set => _ = value; }
    }

    /// <summary>
    /// A user page whose getter throws must not abort registering the pages after it, nor any later save: a recompile
    /// re-registers every user page in one pass.
    /// </summary>
    [Fact]
    public void ReplacedPagesStayListedAndEditable()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        app.Settings.Register(new RootPage());
        app.Settings.Register(new SamplePage());
        app.Settings.Register(new ThrowingGetterPage());
        app.Settings.Save();
        var panel = app.Panels.All.Single(p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(1000, 1600));
        var font = Font.FromFamilyName("sans-serif", 14);
        void Frame() => WorkbenchFrame.Render(gui, surface, font, panel.Render);
        Frame();
        Frame();

        foreach (var id in new[] { "root", "sample" })
        {
            app.Settings.Remove(id);
        }

        var replacement = new RootPage();
        app.Settings.Register(replacement);
        app.Settings.Register(new SamplePage());
        Frame();
        Frame();

        var rows = (IReadOnlyList<TreeItem>)panel.GetType().GetMethod("Rows", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(panel, [app.Settings.Pages])!;
        Assert.Contains(rows, row => row.Id == "Scene Viewer");
        Assert.Contains(rows, row => row.Id == "Audio");
        Assert.Contains(rows, row => row.Id == "Game");
        Assert.NotNull(Find(gui.RootNode!, "settings/throwing/field0/editor"));
    }

    /// <summary>A value stored at what the levels below already give is not an override; one that differs is.</summary>
    [Fact]
    public void StoredValueEqualToInheritedIsNotModified()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        app.Settings.Register(new PersonalPage());
        var panel = app.Panels.All.Single(static p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var page = app.Settings.Pages.Single(static p => p.Id == "layered");
        var field = Autoformers.FormBuilder.Build(new PersonalPage()).Sections
            .SelectMany(static s => s.BodyFields).Single();
        var sourceOf = panel.GetType().GetMethod("SourceOf", BindingFlags.NonPublic | BindingFlags.Instance)!;

        Assert.True(app.Settings.Write("layered", "Value", SettingsScope.User, 1).Succeeded);
        Assert.Equal(SettingsScope.None, sourceOf.Invoke(panel, [page, field]));

        Assert.True(app.Settings.Write("layered", "Value", SettingsScope.User, 7).Succeeded);
        Assert.Equal(SettingsScope.User, sourceOf.Invoke(panel, [page, field]));
    }

    /// <summary>An empty registry renders without choosing a category or inventing a section.</summary>
    [Fact]
    public void EmptyRegistryHasNoCategoryHeading()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        foreach (var page in app.Settings.Pages.ToArray())
        {
            app.Settings.Remove(page.Id);
        }

        var panel = app.Panels.All.Single(static p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        Assert.Null(Find(gui.RootNode!, "settings/heading/Scene Viewer"));
    }

    /// <summary>Search recognizes Gaya option metadata and ordinary member names without exposing other options.</summary>
    [Theory]
    [InlineData("Volume", true)]
    [InlineData("Level", true)]
    [InlineData("loudness", true)]
    [InlineData("Muted", true)]
    [InlineData("missing", false)]
    public void SearchMatchesGayaOptionMetadata(string query, bool matches)
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        foreach (var page in app.Settings.Pages.ToArray())
        {
            app.Settings.Remove(page.Id);
        }

        app.Settings.Register(new SamplePage());
        var panel = app.Panels.All.Single(static p => p.Id == ShellPanels.Settings).Factory(app.Services);
        panel.GetType().GetField("filter", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(panel, query);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);

        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);

        Assert.Equal(matches, Find(gui.RootNode!, "settings/sample/field0/editor") is not null);
        Assert.Null(Find(gui.RootNode!, "settings/sample/field1/editor"));
    }

    [UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
    [EditorSetting("Own", Id = "layered", Order = -100, Scope = SettingsScope.Personal, Scopes = SettingsScope.User)]
    sealed class PersonalPage
    {
        public int Value { get; set; } = 1;
    }

    /// <summary>
    /// Global is always a tab; Workspace and Personal Workspace appear once the project has files for them, and
    /// every tab lists every setting.
    /// </summary>
    [Fact]
    public void ScopeTabsAppearWhenTheProjectHasThem()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        var project = Path.Combine(Path.GetTempPath(), $"gaya-{Guid.NewGuid():N}");
        app.Settings.Register(new PersonalPage());
        var panel = app.Panels.All.Single(static p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);

        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        Assert.NotNull(Find(gui.RootNode!, "settings/scope/User"));
        Assert.Null(Find(gui.RootNode!, "settings/scope/Workspace"));
        Assert.Null(Find(gui.RootNode!, "settings/scope/Personal"));
        Assert.Null(Find(gui.RootNode!, "settings/scope/Studio"));

        app.Settings.BindWorkspace(project);
        app.Settings.BindPersonal(Guid.NewGuid().ToString("D"));
        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        Assert.NotNull(Find(gui.RootNode!, "settings/scope/Workspace"));
        Assert.NotNull(Find(gui.RootNode!, "settings/scope/Personal"));

        panel.GetType().GetField("scope", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(panel, SettingsScope.Personal);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        Assert.NotNull(Find(gui.RootNode!, "settings/layered/field0/editor"));
    }

    /// <summary>A scope with nothing to show says why: no project, no project identity, a filter, or nothing registered.</summary>
    [Theory]
    [InlineData(SettingsScope.Workspace, "")]
    [InlineData(SettingsScope.Personal, "")]
    [InlineData(SettingsScope.Studio, "")]
    [InlineData(SettingsScope.User, "no-such-setting")]
    public void EmptyScopesRenderWithoutPages(SettingsScope scope, string filter)
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        foreach (var page in app.Settings.Pages.ToArray())
        {
            app.Settings.Remove(page.Id);
        }

        app.Settings.BindWorkspace(null);
        app.Settings.BindPersonal(null);
        var panel = app.Panels.All.Single(static p => p.Id == ShellPanels.Settings).Factory(app.Services);
        var type = panel.GetType();
        type.GetField("scope", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(panel, scope);
        type.GetField("filter", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(panel, filter);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(900, 600));
        var font = Font.FromFamilyName("sans-serif", 14);

        WorkbenchFrame.Render(gui, surface, font, panel.Render);
        WorkbenchFrame.Render(gui, surface, font, panel.Render);

        Assert.Null(Find(gui.RootNode!, "settings/layered/field0/editor"));
    }

    static LayoutNode? Find(LayoutNode node, string id)
    {
        if (node.Id == id)
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (Find(child, id) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
