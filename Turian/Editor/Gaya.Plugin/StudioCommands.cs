namespace Gaya.Plugin.Turian;

/// <summary>
/// The studio's menu commands. Each one resolves what it needs from the provider and delegates to
/// the framework-agnostic controllers in <c>Editor.Core</c>, so the Avalonia shell and this one drive
/// identical behavior.
/// </summary>
static class StudioCommands
{
    internal const string OpenCSharpProjectId = "gaya.turian.openCSharpProject";
    internal static readonly string OpenCSharpProjectLabel = L("Open C# Project");

    /// <summary>Registers the project test runner command and its menu entry.</summary>
    /// <param name="context">The plugin registration surface.</param>
    public static void RegisterTests(IPluginContext context) =>
        Add(context, MenuIds.Project, "3", 9, new CommandDescriptor(
                "gaya.turian.tests", L("Run: Test Runner…"),
                static sp => sp.GetRequiredService<IShellHost>().ShowPanel(GayaPlugin.TestRunnerPanelId), HasProject)
        { DynamicLabel = Localized("Test Runner…") });

    /// <summary>Registers every command, its menu entry and its key binding.</summary>
    /// <param name="context">The registration surface handed to the plugin.</param>
    public static void Register(IPluginContext context)
    {
        RegisterFile(context);
        RegisterEdit(context);
        RegisterSolution(context);
        RegisterAssets(context);
        RegisterPlay(context);
        RegisterPlayControls(context);
        RegisterExport(context);
        RegisterHelp(context);
    }

    static void RegisterFile(IPluginContext context)
    {
        Add(context, MenuIds.File, "1", 0, new CommandDescriptor(
            "gaya.turian.newProject", L("File: New Project…"),
            NewProject)
        { DynamicLabel = Localized("New Project…") });
        Add(context, MenuIds.File, "1", 1, new CommandDescriptor(
            "gaya.turian.openProject", L("File: Open Project…"),
            OpenProject)
        { DynamicLabel = Localized("Open…") });

        Add(context, MenuIds.File, "2-save", 2, new CommandDescriptor(
            "gaya.turian.save", L("File: Save"),
            Save,
            static sp => sp.GetRequiredService<AssetWorkspace>().Active is not null)
        { DynamicLabel = Localized("Save") });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.save", KeyboardKey.S, KeyModifiers.Ctrl)
        { WorksInTextInput = true });
        Add(context, MenuIds.File, "2-save", 3, new CommandDescriptor(
            "gaya.turian.saveAll", L("File: Save All"),
            static sp => sp.GetRequiredService<AssetWorkspace>().SaveAll(),
            static sp => sp.GetRequiredService<AssetWorkspace>().Documents.Count > 0)
        { DynamicLabel = Localized("Save All") });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.saveAll", KeyboardKey.S,
            KeyModifiers.Ctrl | KeyModifiers.Shift)
        { WorksInTextInput = true });

        Add(context, MenuIds.File, "4", 0, new CommandDescriptor(
            "gaya.turian.exit", L("File: Exit"),
            Exit)
        { DynamicLabel = Localized("Exit") });
    }

    static void RegisterEdit(IPluginContext context)
    {
        Add(context, MenuIds.Edit, "0", 0, new CommandDescriptor(
            "gaya.turian.undo", L("Edit: Undo"),
            static sp => ActiveHistory(sp).Undo(),
            static sp => ActiveHistory(sp).CanUndo)
        { DynamicLabel = static sp => StepLabel(sp, L("Undo"), ActiveHistory(sp).UndoLabel) });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.undo", KeyboardKey.Z, KeyModifiers.Ctrl));
        Add(context, MenuIds.Edit, "0", 1, new CommandDescriptor(
            "gaya.turian.redo", L("Edit: Redo"),
            static sp => ActiveHistory(sp).Redo(),
            static sp => ActiveHistory(sp).CanRedo)
        { DynamicLabel = static sp => StepLabel(sp, L("Redo"), ActiveHistory(sp).RedoLabel) });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.redo", KeyboardKey.Z, KeyModifiers.Ctrl | KeyModifiers.Shift));
        context.Shortcuts.Add(new KeyBinding("gaya.turian.redo", KeyboardKey.Y, KeyModifiers.Ctrl));

        Add(context, MenuIds.Edit, "2-settings", 1, new CommandDescriptor(
            "gaya.turian.keyboardShortcuts", L("Edit: Keyboard Shortcuts…"),
            static sp => sp.GetRequiredService<IShellHost>().ShowPanel(GayaPlugin.ShortcutsPanelId))
        { DynamicLabel = Localized("Keyboard Shortcuts…") });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.keyboardShortcuts",
            new KeyStroke(KeyboardKey.K, KeyModifiers.Ctrl), new KeyStroke(KeyboardKey.S, KeyModifiers.Ctrl)));
    }

    static void RegisterSolution(IPluginContext context)
    {
        Add(context, MenuIds.Project, "0-solution", 0, new CommandDescriptor(
            "gaya.turian.regenerateCSharpSolution", L("Project: Regenerate C# Solution"),
            RegenerateCSharpSolution,
            HasProject)
        { DynamicLabel = Localized("Regenerate C# Solution") });
        Add(context, MenuIds.Project, "0-solution", 1, new CommandDescriptor(
            OpenCSharpProjectId, L("Project: Open C# Project"),
            OpenCSharpProject,
            HasProject)
        { DynamicLabel = Localized("Open C# Project") });
        context.Shortcuts.Add(new KeyBinding(OpenCSharpProjectId, KeyboardKey.O,
            KeyModifiers.Ctrl | KeyModifiers.Shift));
    }

    static void RegisterAssets(IPluginContext context)
    {
        Add(context, MenuIds.Project, "0-solution", 2, new CommandDescriptor(
            "gaya.turian.recompile", L("Assets: Recompile Scripts"),
            static sp => sp.GetRequiredService<ProjectSession>().RecompileScripts(),
            HasProject)
        { DynamicLabel = Localized("Recompile") });
        Add(context, MenuIds.Project, "0-solution", 3, new CommandDescriptor(
            "gaya.turian.reimportAssets", L("Assets: Reimport All"),
            Reimport,
            HasProject)
        { DynamicLabel = Localized("Reimport Assets") });
    }

    static void RegisterPlay(IPluginContext context)
    {
        Add(context, MenuIds.Project, "3", 2, new CommandDescriptor(
            "gaya.turian.play", L("Run: Play"),
            TogglePlay,
            static sp => PlayActive(sp)
                  || sp.GetRequiredService<SceneTreeController>().CurrentSceneRoot is not null)
        { DynamicLabel = static sp => Translate(sp, PlayActive(sp) ? L("Stop") : L("Play")) });
        Add(context, MenuIds.Project, "3", 3, new CommandDescriptor(
            "gaya.turian.playStartupScene", L("Run: Play Startup Scene"),
            PlayStartupScene,
            HasProject)
        { DynamicLabel = Localized("Play Startup Scene") });

        context.Shortcuts.Add(new KeyBinding("gaya.turian.play", KeyboardKey.F5));
        context.Shortcuts.Add(new KeyBinding("gaya.turian.playPause", KeyboardKey.F6));
        context.Shortcuts.Add(new KeyBinding("gaya.turian.playStep", KeyboardKey.F10));
    }

    static void RegisterPlayControls(IPluginContext context)
    {
        Add(context, MenuIds.Project, "3", 4, new CommandDescriptor(
            "gaya.turian.playPause", L("Run: Pause / Resume"),
            TogglePause,
            static sp => PlayActive(sp))
        {
            DynamicLabel = static sp => Translate(sp, ActivePlayState(sp) == PlayState.Paused ? L("Resume") : L("Pause"))
        });

        Add(context, MenuIds.Project, "3", 5, new CommandDescriptor(
            "gaya.turian.playStep", L("Run: Step Frame"),
            static sp => StepFrame(sp),
            static sp => ActivePlayState(sp) == PlayState.Paused)
        { DynamicLabel = Localized("Step Frame") });
    }

    static void RegisterExport(IPluginContext context)
    {
        Add(context, MenuIds.Project, "export", 0, new CommandDescriptor(
                "gaya.turian.buildProfiles", L("Run: Build Profiles…"),
                static sp => sp.GetRequiredService<IShellHost>().ShowPanel(GayaPlugin.BuildProfilesPanelId),
                HasProject)
        { DynamicLabel = Localized("Build Profiles…") });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.buildProfiles", KeyboardKey.B,
            KeyModifiers.Ctrl | KeyModifiers.Shift));
        Add(context, MenuIds.Project, "export", 1, new CommandDescriptor(
            "gaya.turian.buildAndRun", L("Run: Build and Run"),
            ToggleStandalone,
            HasProject)
        {
            DynamicLabel = static sp =>
            Translate(sp, sp.GetRequiredService<BuildManager>().IsPlaying ? L("Stop Standalone") : L("Build & Run"))
        });
        Add(context, MenuIds.Project, "export", 2, new CommandDescriptor(
                "gaya.turian.export", L("Run: Export"),
                Export,
                HasProject)
        { DynamicLabel = Localized("Export") });
    }

    static void RegisterHelp(IPluginContext context)
    {
        Add(context, MenuIds.Help, "1", 0, new CommandDescriptor(
            "gaya.turian.about", L("Help: About"),
            static sp => sp.GetRequiredService<AboutDialogChrome>().Open())
        { DynamicLabel = Localized("About") });
    }

    // With no document open, project-wide steps such as moving files stay reachable.
    static IDocumentHistory ActiveHistory(IServiceProvider services) =>
        services.GetRequiredService<AssetWorkspace>().History;

    /// <summary>"Undo Rename" or plain "Undo" when there is nothing to name.</summary>
    static string StepLabel(IServiceProvider services, string action, string? step)
    {
        var localization = services.GetRequiredService<StudioLocalization>();
        return step is null ? localization.T(action) : $"{localization.T(action)} {localization.T(step)}";
    }

    static Func<IServiceProvider, string> Localized(string text) => services => Translate(services, text);

    static string Translate(IServiceProvider services, string text) =>
        services.GetRequiredService<StudioLocalization>().T(text);

    static void Add(IPluginContext context, string menuId, string group, int order,
        CommandDescriptor command, string path = "")
    {
        context.Commands.Register(command);
        context.Menus.Add(new MenuItemDescriptor(menuId, command.Id, group, order, path));
    }

    /// <summary>
    /// Shows the project's settings asset of one kind in the inspector and the asset browser. A project
    /// that lists none gets one written with the kind's defaults, the way Flax creates a missing
    /// settings asset.
    /// </summary>
    internal static void OpenProjectSettings(IServiceProvider services, Type type)
    {
        if (services.GetRequiredService<SettingsService>().Settings is not { } project)
        {
            return;
        }

        var existing = ProjectSettingsFiles.Locate(project, type);
        var path = existing ?? ProjectSettingsFiles.Ensure(project, type);
        if (existing is null)
        {
            services.GetRequiredService<AssetImporter>().ReimportNow(path);
        }

        var inspection = services.GetRequiredService<AssetInspectionService>().Inspect(path);
        services.GetRequiredService<NodeInspectorController>().Select(inspection);
        if (inspection is not null)
        {
            services.GetRequiredService<AssetRevealService>().Reveal(inspection.Metadata.Id);
        }

        services.GetRequiredService<IShellHost>().ShowPanel(GayaPlugin.InspectorPanelId);
    }

    /// <summary>Exits, first asking whether to save documents with unsaved edits.</summary>
    static void Exit(IServiceProvider services) =>
        services.GetRequiredService<UnsavedChangesGuard>().Leave(
            L("Some documents have unsaved changes. Save them before exiting?"),
            services.GetRequiredService<IShellHost>().RequestExit);

    static readonly string LeaveProjectQuestion = L("Some documents have unsaved changes. Save them before leaving the project?");

    static bool HasProject(IServiceProvider services) =>
        services.GetRequiredService<SettingsService>().Settings is not null;

    /// <summary>
    /// Asks for a folder to scaffold a project into, then creates and opens it. The folder may be a
    /// new one typed into the dialog's name field or an existing empty one.
    /// </summary>
    static void NewProject(IServiceProvider services)
    {
        var session = services.GetRequiredService<ProjectSession>();
        var localization = services.GetRequiredService<StudioLocalization>();

        services.GetRequiredService<FileDialogChrome>().Show(new FileDialogRequest
        {
            Mode = FileDialogMode.CreateFolder,
            Title = localization.T("New Project"),
            StartPath = ProjectsRoot(services),
            InitialName = "New Project",
            ConfirmLabel = localization.T("Create"),
            Validate = path => Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
                ? localization.T("{0} already exists and is not empty.", Path.GetFileName(path))
                : null,
            OnComplete = path =>
            {
                if (path is not null)
                {
                    services.GetRequiredService<UnsavedChangesGuard>().Leave(LeaveProjectQuestion,
                        () => session.Create(path));
                }
            },
        });
    }

    /// <summary>Asks for a project folder and opens it, refusing one that is not a project.</summary>
    static void OpenProject(IServiceProvider services)
    {
        var session = services.GetRequiredService<ProjectSession>();
        var localization = services.GetRequiredService<StudioLocalization>();

        services.GetRequiredService<FileDialogChrome>().Show(new FileDialogRequest
        {
            Mode = FileDialogMode.SelectFolder,
            Title = localization.T("Open Project"),
            StartPath = ProjectsRoot(services),
            ConfirmLabel = localization.T("Open"),

            // The dialog says so before closing, rather than opening the folder and logging a failure
            // the user has to go and find in the output panel.
            Validate = static path => ProjectValidator.Validate(path)
                .FirstOrDefault(issue => issue.Severity == ProjectIssueSeverity.Error)?.Message,

            OnComplete = path =>
            {
                if (path is not null)
                {
                    services.GetRequiredService<UnsavedChangesGuard>().Leave(LeaveProjectQuestion,
                        () => session.QueueOpen(path));
                }
            },
        });
    }

    /// <summary>
    /// Where a project dialog starts: beside the open project, since projects are usually kept
    /// together, and the user's home when none is open.
    /// </summary>
    static string? ProjectsRoot(IServiceProvider services) =>
        services.GetRequiredService<SettingsService>().Settings?.ProjectAbsoluteDir is { } project
            ? Path.GetDirectoryName(project)
            : null;

    /// <summary>Registers temporary scene creation in the File menu and the global keyboard shortcuts.</summary>
    /// <param name="context">The plugin's command, menu and shortcut registries.</param>
    public static void RegisterNewScene(IPluginContext context)
    {
        Add(context, MenuIds.File, "1", -1, new CommandDescriptor(
            "gaya.turian.newScene", L("File: New Scene"),
            static sp => sp.GetRequiredService<AssetWorkspace>().NewScene(),
            static sp => !sp.GetRequiredService<PlayModeService>().IsActive)
        { DynamicLabel = Localized("New Scene") });
        context.Shortcuts.Add(new KeyBinding("gaya.turian.newScene", KeyboardKey.N, KeyModifiers.Ctrl));
    }

    static void Save(IServiceProvider services)
    {
        var workspace = services.GetRequiredService<AssetWorkspace>();
        if (workspace.Active is { } document)
        {
            workspace.Save(document);
        }
    }

    /// <summary>
    /// Forces a rebuild of every project asset's import cache, except brick bakes and read-only packages,
    /// reporting how many assets are done. Held as a background task so the status bar shows it and the asset
    /// lock is taken.
    /// </summary>
    static void Reimport(IServiceProvider services)
    {
        var settings = services.GetRequiredService<SettingsService>().Settings;
        if (settings is null)
        {
            return;
        }

        var importer = services.GetRequiredService<AssetImporter>();

        services.GetRequiredService<BackgroundTaskRunner>().Run(
            new BackgroundTaskSpec
            {
                Label = L("Reimport assets"),
                Kind = BackgroundTaskKind.Import,
                Locks = EditorLocks.Assets,
                BlocksUi = true,
                Policy = DuplicatePolicy.Drop,
            },
            async (progress, _) =>
            {
                progress.Report(0, settings.AssetsAbsoluteDir);
                await importer.GenerateMetaFilesAsync(settings.AssetsAbsoluteDir, progress, force: true)
                    .ConfigureAwait(false);
                progress.Report(1, L("Reimport complete"));
            });
    }

    /// <summary>
    /// Rewrites the generated projects and solution an external IDE opens, as a project-locked task so it cannot
    /// race a compile, and logs where they are.
    /// </summary>
    static void RegenerateCSharpSolution(IServiceProvider services)
    {
        var settings = services.GetRequiredService<SettingsService>().Settings;
        if (settings is null)
        {
            return;
        }

        var log = services.GetRequiredService<ILogger>();
        services.GetRequiredService<BackgroundTaskRunner>().Run(
            new BackgroundTaskSpec
            {
                Label = L("Regenerate project files"),
                Kind = BackgroundTaskKind.Build,
                Locks = EditorLocks.Project,
                Policy = DuplicatePolicy.Drop,
            },
            (progress, _) =>
            {
                progress.Report(0, L("Generating the projects"));
                var files = ProjectRegeneration.Regenerate(settings, log);
                log.LogInformation("{State}: {Solution}",
                    files.Changed ? "Project files regenerated" : "Project files up to date", files.Solution);
                progress.Report(1, files.Solution);
                return Task.CompletedTask;
            });
    }

    /// <summary>
    /// Regenerates the C# solution and opens it in the external editor, as a project-locked task so it cannot race a
    /// compile. A failed regeneration opens nothing and the task ends failed.
    /// </summary>
    static void OpenCSharpProject(IServiceProvider services)
    {
        var code = services.GetRequiredService<CodeOpener>();
        services.GetRequiredService<BackgroundTaskRunner>().RunWithResult(
            new BackgroundTaskSpec
            {
                Label = OpenCSharpProjectLabel,
                Kind = BackgroundTaskKind.Build,
                Locks = EditorLocks.Project,
                Policy = DuplicatePolicy.Drop,
            },
            async (progress, cancellation) =>
            {
                progress.Report(0, L("Generating the projects"));
                var opened = await code.OpenProjectAsync(cancellation).ConfigureAwait(false);
                return new BackgroundTaskResult(opened, opened ? string.Empty : "The C# project was not opened");
            });
    }

    /// <summary>
    /// Starts or stops the in-process session. Edits are written first so the copy the session runs
    /// loads the same assets that are on disk, and nothing starts while a document cannot be written.
    /// </summary>
    static void TogglePlay(IServiceProvider services)
    {
        FocusGamePanel(services, starting: !PlayActive(services));
        if (services.GetService<StudioPlayProcessSession>() is { } processPlay)
        {
            if (processPlay.IsActive)
            {
                RunProcessTask(services, L("Stopping Play"), _ => processPlay.StopAsync());
                return;
            }
            StartProcessPlay(services, processPlay);
            return;
        }

        var playMode = services.GetRequiredService<PlayModeService>();
        if (playMode.IsActive)
        {
            playMode.Stop();
            return;
        }

        if (!SaveBefore(services, "play"))
        {
            services.GetRequiredService<GamePlayFocus>().Stopped();
            return;
        }

        if (!playMode.Start())
        {
            services.GetRequiredService<GamePlayFocus>().Stopped();
            services.GetRequiredService<ILogger>().LogWarning("Cannot play: open a scene first");
        }
    }

    static void PlayStartupScene(IServiceProvider services)
    {
        var processPlay = services.GetService<StudioPlayProcessSession>();
        var playMode = services.GetRequiredService<PlayModeService>();
        if (PlayActive(services) || !SaveBefore(services, "play"))
        {
            return;
        }

        if (!services.GetRequiredService<ProjectSession>().OpenStartupScene())
        {
            return;
        }

        FocusGamePanel(services, starting: true);
        if (processPlay is not null)
        {
            StartProcessPlay(services, processPlay);
            return;
        }
        if (!playMode.Start())
        {
            services.GetRequiredService<GamePlayFocus>().Stopped();
            services.GetRequiredService<ILogger>().LogWarning("Cannot play the startup scene");
        }
    }

    static void StartProcessPlay(IServiceProvider services, StudioPlayProcessSession processPlay)
    {
        var root = services.GetRequiredService<SceneTreeController>().CurrentSceneRoot;
        if (root is null)
        {
            services.GetRequiredService<ILogger>().LogWarning("Cannot play: open a scene first");
            return;
        }

        string scene;
        try
        {
            scene = Serializer.Serialize(root);
        }
        catch (Exception exception)
        {
            services.GetRequiredService<ILogger>().LogError(exception, "Cannot copy the scene for Play");
            return;
        }
        var documentId = services.GetRequiredService<IDocumentService>().Active?.Id;
        var sceneId = services.GetRequiredService<SceneTreeController>().CurrentAsset?.Id;
        RunProcessTask(services, L("Starting Play"), cancellation => processPlay.StartFromEditorAsync(
            services.GetRequiredService<SettingsService>(), scene, documentId, sceneId, cancellationToken: cancellation));
    }

    static bool SaveBefore(IServiceProvider services, string action) =>
        services.GetRequiredService<UnsavedWork>().SaveBefore(action);

    static void FocusGamePanel(IServiceProvider services, bool starting) =>
        services.GetRequiredService<GamePlayFocus>().Focus(starting);

    static void TogglePause(IServiceProvider services)
    {
        if (services.GetService<StudioPlayProcessSession>() is { IsActive: true } processPlay)
        {
            RunProcessTask(services, L("Updating Play"), _ => processPlay.SetPausedAsync(processPlay.State == PlayState.Playing));
            return;
        }
        var playMode = services.GetRequiredService<PlayModeService>();
        if (playMode.State == PlayState.Playing)
        {
            playMode.Pause();
        }
        else
        {
            playMode.Resume();
        }
    }

    static void StepFrame(IServiceProvider services)
    {
        if (services.GetService<StudioPlayProcessSession>() is { IsActive: true } processPlay)
        {
            RunProcessTask(services, L("Stepping Play"), _ => processPlay.StepAsync());
            return;
        }

        services.GetRequiredService<PlayModeService>().StepFrame();
    }

    static bool PlayActive(IServiceProvider services) =>
        services.GetService<StudioPlayProcessSession>()?.IsActive == true
        || services.GetRequiredService<PlayModeService>().IsActive;

    static PlayState ActivePlayState(IServiceProvider services) =>
        services.GetService<StudioPlayProcessSession>() is { IsActive: true } processPlay
            ? processPlay.State : services.GetRequiredService<PlayModeService>().State;

    static void RunProcessTask(IServiceProvider services, string label, Func<CancellationToken, Task> action) =>
        services.GetRequiredService<BackgroundTaskRunner>().Run(new BackgroundTaskSpec
        {
            Label = label,
            Kind = BackgroundTaskKind.Build,
            Locks = EditorLocks.Project,
            Policy = DuplicatePolicy.Drop,
        }, async (progress, cancellation) =>
        {
            // The label is already the task's title, so the note stays empty; a note would repeat it.
            progress.Report(0);
            await action(cancellation).ConfigureAwait(false);
            progress.Report(1);
        });

    /// <summary>The out-of-process path: builds the standalone runtime and launches it in its own window.</summary>
    static void ToggleStandalone(IServiceProvider services)
    {
        var build = services.GetRequiredService<BuildManager>();
        if (build.IsPlaying)
        {
            build.StopPlay();
            return;
        }

        if (!SaveBefore(services, "build and run"))
        {
            return;
        }

        // A device platform runs the game on the device: export, install and start it there.
        if (build.ActiveProfileDeploys)
        {
            RunExport(services.GetRequiredService<BackgroundTaskRunner>(), () => build.ExportAsync(install: true));
            return;
        }

        services.GetRequiredService<BackgroundTaskRunner>().Run(
            new BackgroundTaskSpec
            {
                Label = L("Build & run"),
                Kind = BackgroundTaskKind.Build,
                Locks = EditorLocks.Project,
                BlocksUi = true,
                Policy = DuplicatePolicy.Drop,
            },
            async (progress, _) =>
            {
                progress.Report(0, L("Building the standalone runtime"));
                await build.PlayAsync().ConfigureAwait(false);
                progress.Report(1, L("Standalone launched"));
            });
    }

    static void Export(IServiceProvider services)
    {
        if (!SaveBefore(services, "export"))
        {
            return;
        }

        var build = services.GetRequiredService<BuildManager>();
        RunExport(services.GetRequiredService<BackgroundTaskRunner>(), () => build.ExportAsync());
    }

    /// <summary>
    /// Runs an export as a blocking background task that the status bar shows. The caller saves the project first.
    /// </summary>
    /// <param name="runner">The studio's background task runner.</param>
    /// <param name="export">Starts the export.</param>
    public static void RunExport(BackgroundTaskRunner runner, Func<Task<BuildTaskStatus>> export)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(export);

        runner.Run(
            new BackgroundTaskSpec
            {
                Label = L("Export"),
                Kind = BackgroundTaskKind.Package,
                Locks = EditorLocks.Project,
                BlocksUi = true,
                Policy = DuplicatePolicy.Drop,
            },
            async (progress, _) =>
            {
                progress.Report(0, L("Packaging the project"));
                var status = await export().ConfigureAwait(false);
                if (status.State != BuildTaskState.Succeeded)
                {
                    throw new InvalidOperationException(status.Message);
                }

                progress.Report(1, status.Message);
            });
    }
}
