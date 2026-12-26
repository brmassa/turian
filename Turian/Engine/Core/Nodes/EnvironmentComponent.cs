namespace Turian.Engine.Core;

/// <summary>The sky around the scene, which is drawn as its background and lights its surfaces.</summary>
[DisallowMultipleComponent]
[ComponentContextMenu("Rendering/Environment")]
[TypeId("2e9d47b1-a5c3-4d68-b0f4-8a61e3c95d17")]
public class EnvironmentComponent : Component
{
    /// <summary>Gets or sets where the sky comes from.</summary>
    public EnvironmentSource Source { get; set; } = EnvironmentSource.Gradient;

    /// <summary>Gets or sets the panorama used when <see cref="Source"/> is a texture.</summary>
    public AssetReference<TextureAsset>? Texture { get; set; }

    /// <summary>Gets or sets the gradient's linear color overhead.</summary>
    [ColorUsage]
    public Vector4 SkyColor { get; set; } = new(0.2f, 0.4f, 0.8f, 1f);

    /// <summary>Gets or sets the gradient's linear color at the horizon.</summary>
    [ColorUsage]
    public Vector4 HorizonColor { get; set; } = new(0.6f, 0.7f, 0.8f, 1f);

    /// <summary>Gets or sets the gradient's linear color underfoot.</summary>
    [ColorUsage]
    public Vector4 GroundColor { get; set; } = new(0.2f, 0.18f, 0.15f, 1f);

    /// <summary>Gets or sets the strength of the sky.</summary>
    public float Intensity
    {
        get;
        set => field = float.IsFinite(value) && value > 0f ? value : 0f;
    } = 1f;

    /// <summary>Gets or sets the turn of the sky about the up axis, in degrees.</summary>
    public float Rotation
    {
        get;
        set => field = float.IsFinite(value) ? value : 0f;
    }

    /// <summary>Gets or sets whether the sky is drawn behind the scene, or only lights it.</summary>
    public bool ShowBackground { get; set; } = true;
}
