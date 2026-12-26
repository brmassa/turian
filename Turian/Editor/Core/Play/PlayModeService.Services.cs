namespace Turian.Editor.Core;

public sealed partial class PlayModeService
{
    /// <summary>
    /// Builds the service provider owned by the running game session.
    /// Mirrors the standalone runtime's registration so scripts behave identically in both. The
    /// graphics device is inherited from the editor, so meshes uploaded during play land on the
    /// same headless device the viewports render with.
    /// </summary>
    ServiceProvider BuildPlayServices()
    {
        var services = new ServiceCollection()
            .AddSingleton(new ApplicationContext(ApplicationKind.Editor,
                Interactive: editorServices.GetService<ApplicationContext>()?.Interactive == true))
            .AddSingleton<ApplicationLifetime>()
            .AddSingleton(logger)
            .AddSingleton(assetDatabase)
            .AddSingleton<ISceneManager>(new SceneManager(assetDatabase))
            .AddSingleton<GameLoopScheduler>()
            .AddSubsystem(LifetimeScope.Session, _ => new DataAssetSession
            {
                Observer = editorServices.GetService<IDataAssetEventObserver>()
            })
            .AddSubsystem(LifetimeScope.Session,
                static scope => new AnimationSystem(scope.Services!.GetRequiredService<ISceneManager>()))
            .AddSingleton<ISessionLifetime>(_ => lifetimes!)
            .AddSingleton<IAssetLoader>(_ => new RuntimeAssetLoader(assetDatabase, () => DataAssets))
            .AddSingleton<IInputSource>(Input)
            .AddSingleton<SafeAreaService>()
            .AddSingleton<UiPointerService>()
            .AddInputActions()
            .AddSimulationLoop();

        // Scripts may ask for the backend's own device type as well as the neutral contract.
        if (editorServices.GetService(typeof(IRenderDevice)) is IRenderDevice device)
        {
            services.AddSingleton(device.GetType(), device).AddSingleton(device);
        }

        AddProjectServices(services);
        ConfigureServices?.Invoke(services);

        AddEngineModules(services);

        var provider = services.BuildServiceProvider();
        try
        {
            LoadActionMaps(provider);
            return provider;
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    void AddEngineModules(IServiceCollection services)
    {
        if (editorServices.GetService(typeof(BuildManager)) is BuildManager buildManager)
        {
            AddGraph(services, buildManager.ActiveUserAssembly);
        }
        else
        {
            var found = TypeRegistry.TryGetType("Usercode.Game", out var gameType);
            AddGraph(services, found ? gameType?.Assembly : null);
        }
    }

    static void AddGraph(IServiceCollection services, ReflectionAssembly? userAssembly) => services.AddEngineModules(
        [.. userAssembly is null ? EngineServiceModules.LoadedGraph() : EngineServiceModules.Graph(userAssembly)]);

    /// <summary>
    /// Puts the project's authored action maps in force for the session, so a script polling
    /// the session's <see cref="IInputActions"/> sees the same bindings a built game would.
    /// </summary>
    void LoadActionMaps(IServiceProvider provider)
    {
        // The project's own settings live on SettingsService; the container's IAppSettings is a blank
        // instance the editor keeps for anything that needs the type before a project is opened.
        if (ProjectSettings() is not { } settings)
        {
            return;
        }

        // The project decides whether a finger also drives the mouse, as it does on the device.
        Input.TouchEmulatesMouse = settings.Get<InputSettings>().TouchEmulatesMouse;
        var maps = InputActionsLoader.Resolve(settings, provider.GetService<IAssetLoader>());

        provider.GetRequiredService<InputActionService>().Load(maps);

        if (maps is not null)
        {
            logger.LogInformation("Input actions: {MapCount} map(s), {ActionCount} action(s) in force",
                maps.Maps.Count, maps.Actions.Count());
        }
    }

    /// <summary>
    /// The open project's settings. The Studio keeps them on <see cref="SettingsService"/> — its
    /// container's <see cref="IAppSettings"/> is a blank instance registered before a project is
    /// opened — while the headless CLI registers the real ones under the interface.
    /// </summary>
    IAppSettings? ProjectSettings()
    {
        if (editorServices.GetService(typeof(SettingsService)) is SettingsService { Settings: { } loaded })
        {
            return loaded;
        }

        return editorServices.GetService(typeof(IAppSettings)) is IAppSettings
        { ProjectAbsoluteDir.Length: > 0 } settings
            ? settings
            : null;
    }

    /// <summary>
    /// Tears the play scope back down after a failed start, so a refused Play leaves the editor
    /// resolving its own services again.
    /// </summary>
    void AbandonPlayServices()
    {
        EndLifetimes();
        playServices?.Dispose();
        playServices = null;
    }

    // Ends the session, then the application's subsystems; a failing subsystem is logged so Stop always completes.
    void EndLifetimes()
    {
        try
        {
            lifetimes?.Dispose();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Play mode subsystems failed to stop");
        }

        lifetimes = null;
        sceneServices = null;
    }

}
