namespace Turian.Engine.Core;

/// <summary>Where the sky around the scene comes from.</summary>
public enum EnvironmentSource
{
    /// <summary>A gradient between the sky, horizon and ground colors.</summary>
    Gradient,

    /// <summary>An equirectangular panorama texture.</summary>
    Texture,
}
