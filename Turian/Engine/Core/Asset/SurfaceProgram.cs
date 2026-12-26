namespace Turian.Engine.Core;

/// <summary>
/// A fragment program a shader graph compiled to SPIR-V at bake time. The runtime only loads these bytes and builds
/// pipelines from them; it never compiles shader source. A null <see cref="Vertex"/> keeps the standard vertex shader.
/// </summary>
/// <param name="Fragment">SPIR-V of the fragment stage, which writes linear HDR, with the standard fragment interface and entry point <c>main</c>.</param>
/// <param name="Vertex">SPIR-V of a vertex stage that replaces the standard vertex shader, or null.</param>
/// <param name="Depth">SPIR-V of the fragment stage of masked shadow maps and the geometry prepass, or null for the standard one.</param>
public sealed record SurfaceProgram(byte[] Fragment, byte[]? Vertex = null, byte[]? Depth = null);
