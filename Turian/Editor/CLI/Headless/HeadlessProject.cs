namespace Turian.Editor.CLI;

/// <summary>
/// A project opened outside the Studio: asset database, scene manager and — when graphics are
/// requested — a headless device from the installed render backend. Scenes load through the same
/// <see cref="SceneManager"/> the Studio and the standalone runtime use.
/// </summary>
sealed class HeadlessProject : IDisposable
{
    readonly ServiceProvider services;

    /// <summary>Gets the project's build settings.</summary>
    public BuildAppSettings Settings { get; }

    /// <summary>Gets the asset database loaded from the project's cache catalog.</summary>
    public AssetDatabase Database { get; }

    /// <summary>Gets the scene manager scenes are loaded through.</summary>
    public SceneManager SceneManager { get; }

    /// <summary>Gets the render backend, or <c>null</c> when the project was opened without graphics.</summary>
    public IEditorRenderBackend? Renderer { get; }

    /// <summary>Gets the backend's headless device, or <c>null</c> when the project was opened without graphics.</summary>
    public IRenderDevice? Device { get; }

    /// <summary>Gets the locale service the project's localization brick registered, or <c>null</c> without one.</summary>
    public ILocaleContext? Locale => services.GetService<ILocaleContext>();

    /// <summary>Gets the project's services for interface construction.</summary>
    public IServiceProvider Services => services;

    HeadlessProject(BuildAppSettings settings, ILogger logger, bool withGraphics, System.Reflection.Assembly? userAssembly,
        ProjectSettingsCollection? overrides, bool allowMissingServices)
    {
        Settings = settings;

        // The bricks' [TypeId] types must be registered before any scene deserialises, or their components
        // fall back to MissingComponent.
        BrickAssemblies.Load(ProjectPackages.ResolveOrEmpty(settings.ProjectAbsoluteDir), logger, settings.ProjectAbsoluteDir);

        // The settings were read before those types were known, so a brick's settings asset was skipped then.
        ProjectSettingsLoader.LoadFromSources(settings, overrides);

        // --reimport writes the catalog this reads, so the two options combine without sharing an instance.
        Database = new AssetDatabase();

        var catalogStatus = Database.LoadCatalogFromProject(settings.ProjectAbsoluteDir);
        if (catalogStatus is AssetCatalogLoadStatus.Unreadable)
        {
            throw new InvalidOperationException(
                $"The asset catalog under '{settings.CacheAbsoluteDir}' exists but could not be read, "
                + "so every asset it indexed is unavailable. Reimport the project to rebuild it.");
        }

        AssetImporter.RepairCachedCatalog(Database, settings, logger);

        if (Database.Assets.Count == 0)
        {
            throw new InvalidOperationException(
                $"No asset catalog found under '{settings.CacheAbsoluteDir}'. Run with --reimport first.");
        }

        SceneManager = new SceneManager(Database);
        if (withGraphics)
        {
            Renderer = EditorRenderBackends.Find()
                       ?? throw new InvalidOperationException("No render backend is installed, so nothing can be drawn.");
            Device = Renderer.CreateDevice(logger, settings);
        }

        var registrations = new ServiceCollection()
            .AddSingleton<IAppSettings>(settings)
            .AddSingleton<LayerFilter>()
            .AddSingleton<IPhysicsQueries, PhysicsQueries>()
            .AddSingleton(Database)
            .AddSingleton<ISceneManager>(SceneManager)
            .AddSingleton<IAssetLoader>(new RuntimeAssetLoader(Database))
            .AddSingleton(new SimulationClock(settings.Get<TimeSettings>()));

        // Components may ask for the backend's own device type as well as the neutral contract.
        if (Device is not null)
        {
            _ = registrations.AddSingleton(Device.GetType(), Device).AddSingleton(Device);
        }

        // A game need not have a class named Usercode.Game, so the loaded user assembly comes first.
        var root = userAssembly ?? (TypeRegistry.TryGetType("Usercode.Game", out var gameType) ? gameType?.Assembly : null);
        registrations.AddEngineModules([.. root is null ? EngineServiceModules.LoadedGraph() : EngineServiceModules.Graph(root)]);

        services = registrations.BuildServiceProvider();
        SceneManager.BindServices(services, allowMissingServices);
    }

    /// <summary>
    /// Opens <paramref name="settings"/>' project.
    /// </summary>
    /// <param name="settings">The project's build settings.</param>
    /// <param name="logger">The logger progress is reported through.</param>
    /// <param name="withGraphics">Whether to create a headless render device.</param>
    /// <param name="userAssembly">The loaded user-code assembly whose modules the game registers, if any.</param>
    /// <param name="overrides">Settings replacing the project's of the same kind, such as a build profile's.</param>
    /// <param name="allowMissingServices">
    /// Loads scenes whose components need services only a play session registers, such as the input source.
    /// </param>
    /// <returns>The opened project.</returns>
    public static HeadlessProject Open(BuildAppSettings settings, ILogger logger, bool withGraphics,
        System.Reflection.Assembly? userAssembly = null, ProjectSettingsCollection? overrides = null,
        bool allowMissingServices = false) =>
        new(settings, logger, withGraphics, userAssembly, overrides, allowMissingServices);

    /// <summary>
    /// Loads a scene and returns its root node.
    /// </summary>
    /// <param name="sceneReference">
    /// An asset id, a path to a serialized scene, or <c>null</c> to load the project's startup scene.
    /// </param>
    /// <returns>The loaded root node.</returns>
    public Node LoadScene(string? sceneReference)
    {
        return LoadSceneRoot(sceneReference);
    }

    Node LoadSceneRoot(string? sceneReference)
    {
        if (string.IsNullOrWhiteSpace(sceneReference))
        {
            var startup = Settings.Get<PlayerSettings>().StartupScene?.AssetId ?? Guid.Empty;
            if (startup == Guid.Empty)
            {
                throw new InvalidOperationException(
                    "The project defines no StartupScene. Pass --scene with an asset id or a file path.");
            }

            return SceneManager.LoadNodeAsync(startup).GetAwaiter().GetResult();
        }

        if (Guid.TryParse(sceneReference, out var assetId))
        {
            return SceneManager.LoadNodeAsync(assetId).GetAwaiter().GetResult();
        }

        var path = Path.GetFullPath(sceneReference);
        return SceneManager.LoadNodeAsync(path).GetAwaiter().GetResult();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        services.Dispose();
        Renderer?.ReleaseCachedModels();
    }
}
