namespace Turian.Engine.Core;

/// <summary>
/// Represents a Vulkan graphics context and device manager.
/// </summary>
public class Vulkan : IRenderDevice
{
    /// <summary>
    /// Gets the Vulkan API instance.
    /// </summary>
    public Vk Vk { get; init; }

    /// <summary>
    /// Gets the Vulkan device.
    /// </summary>
    public Device Device { get; init; }

    /// <summary>
    /// Gets the project's graphics settings as they are now, or <c>null</c> without a project, which means the
    /// declared defaults. Renderers read this every frame, so an edit applies to the next one.
    /// </summary>
    public GraphicsSettings? GraphicsSettings => settings?.Get<GraphicsSettings>();

    readonly IAppSettings? settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vulkan"/> class presenting to a surface host.
    /// </summary>
    /// <param name="surfaceHost">The host whose surface the device presents to.</param>
    /// <param name="logger">The logger used for reporting startup progress.</param>
    /// <param name="settings">The project settings the device reads its MSAA sample count from, or <c>null</c>.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="surfaceHost"/> is <c>null</c>.</exception>
    public Vulkan(ISurfaceHost surfaceHost, ILogger logger, IAppSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(surfaceHost);
        this.settings = settings;

        Vk = Vk.GetApi();
        Device = new Device(Vk, surfaceHost, RequestedMsaaSamples(settings), ValidationLayers(settings), logger);

        logger.Lap("startup", "got vk");
    }

    /// <summary>
    /// Initializes a headless instance of the <see cref="Vulkan"/> class (no window surface).
    /// Use this in the editor process where rendering goes to offscreen targets, not a swapchain.
    /// </summary>
    /// <param name="logger">The logger used for reporting startup progress.</param>
    /// <param name="settings">The project settings the device reads its MSAA sample count from, or <c>null</c>.</param>
    public Vulkan(ILogger logger, IAppSettings? settings = null)
    {
        this.settings = settings;
        Vk = Vk.GetApi();
        Device = new Device(Vk, requestedMsaaSamples: RequestedMsaaSamples(settings),
            validationLayers: ValidationLayers(settings), logger: logger);

        logger.Lap("startup", "Vulkan headless device ready");
    }

    static int RequestedMsaaSamples(IAppSettings? settings) =>
        settings?.Get<GraphicsSettings>().MsaaSamples ?? GraphicsSettings.DefaultMsaaSamples;

    static bool ValidationLayers(IAppSettings? settings) =>
        settings?.Get<GraphicsSettings>().ValidationLayers ?? false;

    /// <inheritdoc />
    public Model? GetModel(Guid modelAssetId, AssetDatabase assets) =>
        new ModelAsset { Id = modelAssetId }.GetContent(this, assets);
}
