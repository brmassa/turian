namespace Gaya.Plugin.Turian;

/// <summary>
/// Built-in plugin that turns the bare Gaya workbench into the Turian game studio: the scene
/// tree, inspector and output panels, plus their menu entries. It registers the framework-agnostic
/// controllers from <c>Turian.Editor.Core</c> and opens the project named by <c>--project</c>.
/// </summary>
[Plugin("gaya.turian", "Turian Game Studio")]
public sealed class GayaPlugin : IPlugin
{
    IReadOnlyList<string> args = [];

    // Set on the thread that swaps the user assembly; the open scenes are rebuilt on the UI thread in Tick.
    volatile bool openScenesStale;

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        args = context.CommandLineArgs;
        RegisterServices(context);
        RegisterDocumentFollowers(context);
        RegisterLivePlugins(context);
        RegisterSettings(context);
        ViewportThemeTokens.Register(context.Themes);
        RegisterPanels(context);
        RegisterTestPanel(context);
        RegisterShellChrome(context);
        RegisterBrickServices(context);
        RegisterDialogs(context);
        StudioCommands.Register(context);
        StudioCommands.RegisterTests(context);
        StudioCommands.RegisterNewScene(context);
        PanelCommands.Register(context);
    }


    static void RegisterServices(IPluginContext context)
    {
        context.Services.AddEditorServices(context.Logger);
        context.Services.AddSingleton(_ => new StudioPlayProcessSession(Environment.ProcessPath,
            LogBuffer.Provider.CreateLogger("Project.Play"), LogBuffer.Provider.CreateLogger("Studio.Play")));
        context.Services.AddSingleton<IUiBlocker, BackgroundTaskUiBlocker>();
        context.Services.AddSingleton<GameKeyboardInput>();
        context.Services.AddSingleton<IWindowIdentity, ProjectWindowIdentity>();
        context.Services.AddSingleton<StudioLocalization>();
        context.Services.AddSingleton<SceneTreeAdornmentCatalog>();
        context.Services.AddSingleton<IShellLocalization>(sp => sp.GetRequiredService<StudioLocalization>());
        context.Services.AddSingleton(sp => new ProjectSession(sp, context.Logger));
        context.Services.AddSingleton<IBrickApplier>(sp => sp.GetRequiredService<ProjectSession>());
        context.Services.AddSingleton<IProjectEditorBricks>(sp => sp.GetRequiredService<ProjectSession>());

        // The registries outlive Configure, so the bridge can keep republishing into them as the user
        // assembly is swapped by a recompile.
        context.Services.AddSingleton(sp => new UserMenuBridge(
            sp.GetRequiredService<UserMenuCatalog>(), context.Commands, context.Menus, context.Logger));

        context.Services.AddSingleton(sp => new ProjectSettingsMenuBridge(
            sp.GetRequiredService<SettingsService>(), context.Commands, context.Menus));

        context.Services.AddSingleton(sp => new UserSettingsBridge(
            sp.GetRequiredService<UserSettingsCatalog>(), context.Settings, context.Logger));
        context.Services.AddSingleton(_ => new PlatformSettingsBridge(context.Settings));

        context.Services.AddSingleton(sp => new ExternalEditorFieldEditor(
            sp.GetRequiredService<IExternalEditorRegistry>(), sp.GetRequiredService<ExternalEditorLauncher>(),
            new FileDialogProgramPicker(sp.GetRequiredService<FileDialogChrome>()),
            sp.GetRequiredService<SettingsService>(), sp.GetService<IShellLocalization>()));
        context.Services.AddSingleton(sp => new ExternalEditorBridge(
            sp.GetRequiredService<ExternalEditorSettings>(), sp.GetRequiredService<ExternalEditorLauncher>(),
            sp.GetRequiredService<IEditorSettings>(), sp.GetService<ISettingsFieldEditors>(),
            sp.GetRequiredService<ExternalEditorFieldEditor>(), sp.GetRequiredService<IExternalEditorRegistry>()));

        context.Services.AddSingleton(sp => new UserPanelBridge(
            sp.GetRequiredService<UserPanelCatalog>(), context.Panels, context.Commands, context.Menus, context.Logger));

        context.Services.AddSingleton(sp => new NewAssetMenuBridge(
            sp.GetRequiredService<AssetCreationCatalog>(), sp.GetRequiredService<EditorAssemblySet>(),
            context.Commands, context.Menus));

        context.Services.AddSingleton<OutputRevealService>();

        context.Services.AddSingleton(sp => new OutputLogBridge(
            sp.GetRequiredService<OutputPanelSettings>(),
            sp.GetRequiredService<PlayModeService>(),
            sp.GetRequiredService<BuildManager>(),
            sp.GetService<StudioPlayProcessSession>()));
    }

    // What follows the open tabs: the running scene's tab, each tab's selection and the workbench's documents.
    static void RegisterDocumentFollowers(IPluginContext context)
    {
        context.Services.AddSingleton<RuntimeInspection>();
        context.Services.AddSingleton(static sp => new PlayingDocument(
            sp.GetRequiredService<PlayModeService>(), sp.GetRequiredService<IDocumentService>(),
            sp.GetService<StudioPlayProcessSession>()));
        context.Services.AddSingleton(static sp => new DocumentSelectionMemory(
            sp.GetRequiredService<IDocumentService>(), sp.GetRequiredService<NodeInspectorController>(),
            sp.GetRequiredService<SceneTreeController>(), sp.GetRequiredService<InspectorSourceCatalog>()));
        context.Services.AddSingleton(static sp => new DocumentWorkspaceBridge(
            sp.GetRequiredService<AssetWorkspace>(), sp.GetRequiredService<IDocumentService>()));
    }

    // Project editor bricks load when a project opens, so their plugins get the registries kept from this call.
    static void RegisterLivePlugins(IPluginContext context) =>
        context.Services.AddSingleton(sp => new LivePluginBridge(
            () => sp.GetRequiredService<EditorAssemblySet>().Current,
            () => sp.GetRequiredService<SettingsService>().Settings?.ProjectAbsoluteDir,
            new LivePluginContext(sp, context.Panels, context.Commands, context.Menus)
            {
                DocumentKinds = context.DocumentKinds,
            },
            context.Logger, sp.GetRequiredService<EditorNotifications>(),
            sp.GetRequiredService<WorkspaceDocumentKindRegistry>()));

    static void RegisterPanels(IPluginContext context)
    {
        SceneDocumentPanels.Register(context);

        var inspectorInstances = new InspectorInstances(context.Panels);
        inspectorInstances.RegisterInitial(InspectorPanelId);
        context.Services.AddSingleton(inspectorInstances);

        context.Commands.Register(new CommandDescriptor(
            "gaya.turian.inspector.new", L("Window: New Inspector"),
            static sp => sp.GetRequiredService<IShellHost>().ShowPanel(
                sp.GetRequiredService<InspectorInstances>().CreateAdditional()))
        { MenuLabel = L("New Inspector") });
        context.Menus.Add(new MenuItemDescriptor(MenuIds.View, "gaya.turian.inspector.new", "8"));

        context.Panels.Register(new PanelDescriptor(
            AssetsPanelId, L("Assets"), PanelPlacement.Bottom,
            static sp => new AssetBrowserPanel(
                sp.GetRequiredService<AssetFileSystem>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<AssetOpenService>(),
                sp.GetRequiredService<AssetInspectionService>(),
                sp.GetRequiredService<NodeInspectorController>(),
                sp.GetRequiredService<AssetRevealService>(),
                sp.GetRequiredService<AssetCreationCatalog>(),
                sp.GetRequiredService<AssetBrowserSettings>(),
                sp.GetRequiredService<IEditorSettings>(),
                sp.GetRequiredService<AssetTypeCatalog>(),
                sp.GetRequiredService<PrefabAuthoring>(),
                sp.GetRequiredService<AssetFileOperations>(),
                sp.GetRequiredService<BricksController>(),
                sp.GetRequiredService<ConfirmDialogChrome>(),
                sp.GetRequiredService<BuildManager>(),
                sp.GetService<IEditorRenderBackend>()?.CreateThumbnailRenderer(sp.GetRequiredService<IRenderDevice>(),
                    sp.GetRequiredService<AssetDatabase>(), sp.GetRequiredService<AssetPreviewCatalog>()),
                sp.GetRequiredService<AssetImporter>(),
                new AssetLabelService(sp.GetRequiredService<AssetImporter>(), sp.GetRequiredService<UndoService>()),
                sp.GetRequiredService<AssetDatabase>(),
                sp.GetRequiredService<FileDialogChrome>())));

        context.Panels.Register(new PanelDescriptor(
            OutputPanelId, L("Output"), PanelPlacement.Bottom,
            static sp => new OutputPanel(
                sp.GetRequiredService<ILogger>(),
                sp.GetRequiredService<OutputPanelSettings>(),
                sp.GetRequiredService<OutputLogBridge>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<IFocusTracker>(),
                sp.GetRequiredService<StudioLocalization>(),
                sp.GetRequiredService<OutputRevealService>(),
                sp.GetRequiredService<FileDialogChrome>(),
                sp.GetRequiredService<CodeOpener>())));

        context.Panels.Register(new PanelDescriptor(
            TasksPanelId, L("Background Tasks"), PanelPlacement.Bottom,
            static sp => new BackgroundTasksPanel(
                sp.GetRequiredService<BackgroundTaskManager>(), sp.GetRequiredService<StudioLocalization>()))
        { OpenByDefault = false });

        context.Panels.Register(new PanelDescriptor(
            ShortcutsPanelId, L("Shortcuts"), PanelPlacement.Center,
            static sp => new ShortcutsPanel(
                sp.GetRequiredService<IShortcutService>(),
                sp.GetRequiredService<ICommandCatalog>(),
                sp.GetRequiredService<IPanelAccessor>(),
                sp.GetRequiredService<StudioLocalization>()))
        { OpenByDefault = false });

        context.Panels.Register(new PanelDescriptor(
            BuildProfilesPanelId, L("Build Profiles"), PanelPlacement.Center,
            static sp => new BuildProfilesPanel(
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<AssetInspectionService>(),
                sp.GetRequiredService<AssetAutoSave>(),
                sp.GetRequiredService<UndoService>(),
                new ReferenceDrawer(
                    sp.GetRequiredService<ReferencePicker>(),
                    sp.GetRequiredService<NodeInspectorController>(),
                    sp.GetRequiredService<AssetRevealService>()),
                sp.GetRequiredService<BuildManager>(),
                sp.GetRequiredService<BackgroundTaskRunner>(),
                sp.GetRequiredService<UnsavedWork>(),
                sp.GetRequiredService<StudioLocalization>()))
        { OpenByDefault = false });
    }

    static void RegisterTestPanel(IPluginContext context) => context.Panels.Register(new PanelDescriptor(
        TestRunnerPanelId, L("Test Runner"), PanelPlacement.Center,
        static sp => new TestRunnerPanel(sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<BackgroundTaskRunner>(), sp.GetRequiredService<PlayModeService>(),
            sp.GetRequiredService<BuildManager>(), sp.GetRequiredService<UnsavedWork>(),
            sp.GetRequiredService<ILogger>(), sp.GetRequiredService<StudioLocalization>()))
    { OpenByDefault = false });

    static void RegisterShellChrome(IPluginContext context)
    {
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.projectSwitcher", ChromeSlot.MenuBar,
            static sp => new ProjectSwitcherChrome(
                sp.GetRequiredService<RecentProjectsSettings>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<ProjectSession>(),
                sp.GetRequiredService<ICommandDispatcher>(),
                sp.GetRequiredService<IEditorSettings>(),
                sp.GetRequiredService<UnsavedChangesGuard>(),
                sp.GetRequiredService<StudioLocalization>())));
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.openCSharpProjectToolbar", ChromeSlot.MenuBar,
            static sp => new OpenCSharpProjectChrome(
                sp.GetRequiredService<ICommandDispatcher>(), sp.GetRequiredService<StudioLocalization>())));
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.playToolbar", ChromeSlot.MenuBar,
            static sp => new PlayToolbarChrome(
                sp.GetRequiredService<ICommandDispatcher>(),
                sp.GetRequiredService<PlayModeService>(), sp.GetService<StudioPlayProcessSession>())));

        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.documentTabs", ChromeSlot.TopBar,
            static sp => new DocumentTabsChrome(
                sp.GetRequiredService<AssetWorkspace>(),
                sp.GetRequiredService<UnsavedChangesDialogChrome>(),
                sp.GetRequiredService<StudioLocalization>()),
            DocumentTabsChrome.Height));

        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.lastLog", ChromeSlot.StatusBar,
            static sp => new LastLogChrome(
                sp.GetRequiredService<OutputRevealService>(), sp.GetRequiredService<IShellHost>(),
                sp.GetRequiredService<StudioLocalization>()),
            TaskBarChrome.Height, Order: -10, Weight: 4f));

        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.taskBar", ChromeSlot.StatusBar,
            static sp => new TaskBarChrome(
                sp.GetRequiredService<BackgroundTaskManager>(), sp.GetRequiredService<IShellHost>(),
                sp.GetRequiredService<StudioLocalization>()),
            TaskBarChrome.Height));
    }

    static void RegisterBrickServices(IPluginContext context)
    {
        // The Bricks panel belongs to the host; the project's bricks, tasks, inspector and dialogs plug into it.
        context.Services.AddSingleton<IProjectBricks>(static sp => sp.GetRequiredService<TurianProjectBricks>());
        context.Services.AddSingleton<IBrickTaskRunner>(static sp => sp.GetRequiredService<TurianProjectBricks>());
        context.Services.AddSingleton<IBrickInspector>(static sp => new TurianBrickInspector(
            sp.GetRequiredService<NodeInspectorController>(), sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<StudioLocalization>()));
        context.Services.AddSingleton<IBrickFileDialogs>(static sp => new BrickFileDialogs(
            sp.GetRequiredService<FileDialogChrome>()));
    }

    static void RegisterDialogs(IPluginContext context)
    {
        context.Services.AddSingleton<FileDialogChrome>();
        context.Services.AddSingleton<IEditorSaveDialog>(static sp => sp.GetRequiredService<FileDialogChrome>());
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.fileDialog", ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<FileDialogChrome>()));

        context.Services.AddSingleton<UnsavedChangesDialogChrome>();
        context.Services.AddSingleton<UnsavedChangesGuard>();
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.unsavedChangesDialog", ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<UnsavedChangesDialogChrome>()));

        context.Services.AddSingleton<ConfirmDialogChrome>();
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.confirmDialog", ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<ConfirmDialogChrome>()));

        context.Services.AddSingleton<AboutDialogChrome>();
        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.aboutDialog", ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<AboutDialogChrome>()));

        context.Chrome.Register(new ChromeDescriptor(
            "gaya.turian.notifications", ChromeSlot.Overlay,
            static sp => new NotificationsChrome(
                sp.GetRequiredService<EditorNotifications>(), sp.GetRequiredService<StudioLocalization>())));
    }

    /// <summary>The keybindings editor's id, which the File menu's entry brings to the front.</summary>
    public const string ShortcutsPanelId = "gaya.turian.shortcuts";

    /// <summary>The Build Profiles window's id, which the Project menu's entry brings to the front.</summary>
    public const string BuildProfilesPanelId = "gaya.turian.buildProfiles";

    /// <summary>The component test runner panel's id.</summary>
    public const string TestRunnerPanelId = "gaya.turian.tests";

    /// <summary>The Bricks panel's id, which the Project menu's entry brings to the front.</summary>
    public const string BricksPanelId = BricksPanel.PanelId;

    /// <summary>The Inspector's id, which Project Settings brings to the front.</summary>
    public const string InspectorPanelId = "gaya.turian.inspector";

    /// <summary>The Scene Tree panel's id, which is also the context its shortcuts fire in.</summary>
    public const string SceneTreePanelId = "gaya.turian.sceneTree";

    /// <summary>The Scene viewport's id, which is also the context its shortcuts fire in.</summary>
    public const string ViewportPanelId = "gaya.turian.viewport";

    /// <summary>The Game panel's id and focus context.</summary>
    public const string GamePanelId = "gaya.turian.game";

    /// <summary>The Asset browser's id, which is also the context its shortcuts fire in.</summary>
    public const string AssetsPanelId = "gaya.turian.assets";

    /// <summary>The Output console's id, which is also the context whose tab strip bears its … menu.</summary>
    public const string OutputPanelId = "gaya.turian.output";

    /// <summary>The Background Tasks panel's id.</summary>
    public const string TasksPanelId = "gaya.turian.tasks";

    /// <summary>
    /// The studio's own settings pages. Each one is a plain object carrying <c>[EditorSetting]</c>, the
    /// same way user code declares its own, and is registered as a service so whatever the page
    /// configures can read it.
    /// </summary>
    static void RegisterSettings(IPluginContext context)
    {
        var camera = new EditorCameraSettings();
        var grid = camera.Grid;
        var recent = new RecentProjectsSettings();
        var language = new StudioLanguageSettings();
        var inspector = new InspectorSettings();

        context.Services.AddSingleton<SceneNavigationBindings>();
        context.Services.AddSingleton(sp =>
        {
            camera.Navigation = sp.GetRequiredService<SceneNavigationBindings>();
            camera.Store = sp.GetRequiredService<IEditorSettings>();
            return camera;
        });
        context.Services.AddSingleton(grid);
        context.Services.AddSingleton(camera.View);
        context.Services.AddSingleton(camera.Gizmos);
        context.Services.AddSingleton(camera.Tools);
        context.Services.AddSingleton(recent);
        context.Services.AddSingleton(language);
        context.Services.AddSingleton(inspector);
        var assetBrowser = new AssetBrowserSettings();
        context.Services.AddSingleton(assetBrowser);
        context.Services.AddSingleton(sp => new LocalizationBridge(language,
            sp.GetRequiredService<StudioLocalization>(), sp.GetRequiredService<IEditorSettings>()));
        var output = new OutputPanelSettings();
        context.Services.AddSingleton(output);
        var gameView = new GameViewSettings();
        context.Services.AddSingleton(gameView);
        context.Services.AddSingleton(sp => new GameViewPresetCatalog(sp.GetService<AssetDatabase>(), sp.GetService<AssetImporter>()));
        context.Services.AddSingleton(sp => new GameViewPresetPicker(sp.GetRequiredService<GameViewPresetCatalog>(),
            sp.GetRequiredService<StudioLocalization>(), sp));
        context.Services.AddSingleton(sp => new GameViewPresetFieldEditor(sp.GetRequiredService<GameViewPresetPicker>()));
        context.Services.AddSingleton(sp =>
        {
            var focus = new GamePlayFocus(sp.GetRequiredService<IShellHost>(), sp.GetRequiredService<IFocusTracker>(),
                gameView);
            focus.Attach(sp.GetRequiredService<PlayModeService>());
            return focus;
        });
        var externalEditor = new ExternalEditorSettings();
        context.Services.AddSingleton(externalEditor);

        context.Settings.Register(language);
        context.Settings.Register(camera);
        context.Settings.Register(grid);
        context.Settings.Register(camera.View);
        context.Settings.Register(camera.Gizmos);
        context.Settings.Register(camera.Tools);
        context.Settings.Register(assetBrowser);
        context.Settings.Register(inspector);
        context.Settings.Register(recent);
        context.Settings.Register(output);
        context.Settings.Register(gameView);
        context.Settings.Register(externalEditor);

    }

    /// <summary>
    /// Advances the play session. It runs in this process, so nothing else moves it forward, and it
    /// must keep running while the Scene panel is behind another dock tab.
    /// </summary>
    /// <param name="services">The built provider.</param>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void Tick(IServiceProvider services, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.GetRequiredService<ProjectSession>().TickStartup())
        {
            return;
        }

        // Open scenes keep the component types of the assembly they loaded with, so a swap (scripts that loaded
        // after a failed start, or a hot reload) leaves their MissingComponent nodes. Rebuilding them keeps the edits.
        var buildManager = services.GetRequiredService<BuildManager>();
        if (openScenesStale && buildManager.IsAssemblyLoaded)
        {
            openScenesStale = false;

            // The new assembly may define settings types the open read as missing; scenes rebind to the same types.
            services.GetRequiredService<ProjectSession>().ReloadSettings();
            services.GetRequiredService<SceneTreeController>().RebindLoadedScenes();
        }

        var playMode = services.GetRequiredService<PlayModeService>();
        var processPlay = services.GetService<StudioPlayProcessSession>();
        var processActive = processPlay?.IsActive == true;
        services.GetRequiredService<GamePlayFocus>().Update(processActive);
        services.GetRequiredService<GameKeyboardInput>().EndFrame(
            processPlay is not null ? new ProcessPlayInputSink(processPlay) : new BufferedPlayInputSink(playMode.Input),
            (processActive ? processPlay!.State : playMode.State) == PlayState.Playing
                && !services.GetRequiredService<IUiBlocker>().IsBlocked,
            services.GetRequiredService<IFocusTracker>().ActivePanelId == GamePanelId);
        services.GetRequiredService<OutputLogBridge>().Tick();
        services.GetRequiredService<PlayingDocument>().Tick();
        if (playMode.IsActive)
        {
            playMode.Tick(deltaTime);
        }

        services.GetRequiredService<UndoService>().Flush();
        services.GetRequiredService<AssetAutoSave>().Flush();
        services.GetRequiredService<SceneRecovery>().Tick();
        services.GetRequiredService<LivePluginBridge>().Sync();
        services.GetRequiredService<UserMenuBridge>().Sync();
        services.GetRequiredService<NewAssetMenuBridge>().Sync();
        services.GetRequiredService<ProjectSettingsMenuBridge>().Sync();
        services.GetRequiredService<UserSettingsBridge>().Sync();
        services.GetRequiredService<PlatformSettingsBridge>().Sync();
        services.GetRequiredService<UserPanelBridge>().Sync();
    }

    /// <inheritdoc />
    public void Stop(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetRequiredService<ProjectSession>().FinishStartup();

        // Closing the window asks about unsaved work first, so what is still dirty here was never answered (a script
        // ended, or the host stopped); it is neither saved nor silently dropped without a word.
        services.GetRequiredService<AssetAutoSave>().Flush(force: true);
        if (services.GetRequiredService<UnsavedWork>().UnsavedDocumentTitles() is { Count: > 0 } titles)
        {
            services.GetRequiredService<ILogger>().LogWarning(
                "Exiting without saving documents with unsaved changes: {Documents}", string.Join(", ", titles));
        }

        // Copies of unsaved scenes survive a dirty exit, so the next start can still restore them.
        if (!services.GetRequiredService<UnsavedWork>().Any)
        {
            services.GetRequiredService<SceneRecovery>().ForgetAll();
        }

        services.GetRequiredService<ProjectSession>().SaveSession();

        // Released while every service is still alive, and after the session recorded the open documents.
        services.GetRequiredService<LivePluginBridge>().Dispose();
        services.GetRequiredService<IEditorSettings>().Save();
    }

    string? ArgumentValue(string name)
    {
        var index = args.ToList().IndexOf(name);
        return index >= 0 && index < args.Count - 1 ? args[index + 1] : null;
    }

    /// <inheritdoc />
    public void Start(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // BuildManager publishes a static Instance that AssetImporter's constructor requires, so it
        // has to exist before anything that pulls in the scene tree.
        // Scripts are checked in a helper process before Studio loads them, so a fatal error in them ends only the helper.
        var build = services.GetRequiredService<BuildManager>();
        build.Probe = new UserCodeProbe(
            Environment.ProcessPath ?? throw new InvalidOperationException("Studio's executable path is unknown."),
            services.GetRequiredService<ILogger>()).ProbeAsync;
        build.UserAssembliesChanged += () => openScenesStale = true;
        if (services.GetService(typeof(ISceneManager)) is SceneManager sceneManager)
        {
            sceneManager.BindServices(services, allowMissingServices: true);
        }

        services.GetRequiredService<OutputLogBridge>();
        services.GetRequiredService<SceneDocumentBinder>().Attach();

        // The followers subscribe before the bridge starts publishing tabs, so none misses an event.
        services.GetRequiredService<PlayingDocument>();
        services.GetRequiredService<DocumentSelectionMemory>();
        services.GetRequiredService<DocumentWorkspaceBridge>();

        // An undone or redone asset edit is saved like any other edit to it.
        services.GetRequiredService<UndoService>().AssetRestored +=
            services.GetRequiredService<AssetAutoSave>().MarkChanged;

        // Brick document kinds and panels have to be there before a project's documents are restored.
        var livePlugins = services.GetRequiredService<LivePluginBridge>();
        services.GetRequiredService<ProjectSession>().Restoring += livePlugins.Sync;
        livePlugins.Sync();
        services.GetRequiredService<UserMenuBridge>().Sync();
        services.GetRequiredService<NewAssetMenuBridge>().Sync();
        services.GetRequiredService<UserSettingsBridge>().Sync();
        services.GetRequiredService<PlatformSettingsBridge>().Sync();
        services.GetRequiredService<UserPanelBridge>().Sync();
        services.GetRequiredService<ExternalEditorBridge>().Start();
        if (services.GetService<ISettingsFieldEditors>() is { } fieldEditors)
        {
            fieldEditors.Drawers = TurianForms.ForSettings(services.GetRequiredService<LayerFilter>());
            services.GetRequiredService<GameViewPresetFieldEditor>().Register(fieldEditors);
            new GameViewScaleFieldEditor().Register(fieldEditors);
        }

        // Resolving the bridge is what starts it: it applies the stored theme and follows the menu.
        services.GetRequiredService<LocalizationBridge>();

        // Workspace-scoped pages are stored inside the project, so they can only be restored once one
        // is open — and re-restored when the user opens another.
        var editorSettings = services.GetRequiredService<IEditorSettings>();
        services.GetRequiredService<SettingsService>().SettingsLoaded +=
            project =>
            {
                editorSettings.BindWorkspace(project.ProjectAbsoluteDir);

                // Personal values are keyed by the project's own identity, so they follow it when the
                // folder is renamed or moved. A project without a project asset has no identity yet.
                editorSettings.BindPersonal(ProjectAsset.Load(project.AssetsAbsoluteDir)?.Id.ToString("D"));
                var recent = services.GetRequiredService<RecentProjectsSettings>();
                recent.Add(project.ProjectAbsoluteDir);
                editorSettings.NotifyChanged("gaya.turian.recentProjects");

                // A standby Play worker is prepared while the project is idle, so Play starts without its setup.
                services.GetService<StudioPlayProcessSession>()?.KeepWarm(services.GetRequiredService<SettingsService>());
            };

        var projectPath = ProjectBootstrapper.ParseProjectArgument([.. args]);
        if (projectPath is null)
        {
            return;
        }

        var session = services.GetRequiredService<ProjectSession>();
        if (args.FirstOrDefault() is "--dump" or "--script")
        {
            session.Open(projectPath, ArgumentValue("--scene"));
        }
        else
        {
            session.QueueOpen(projectPath, ArgumentValue("--scene"));
        }
    }
}
