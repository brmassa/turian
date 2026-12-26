namespace Gaya.Plugin.Turian;

/// <summary>
/// The English words of the enums the shell draws by name, each declared with <c>L</c> so the string export lists them;
/// the draw site translates the result.
/// </summary>
static class StudioEnumText
{
    /// <summary>The word of a log level in the Output panel's detail pane.</summary>
    /// <param name="level">The level to name.</param>
    /// <returns>The authored English word.</returns>
    public static string Name(LogLevel level) => level switch
    {
        LogLevel.Trace => L("Trace"),
        LogLevel.Debug => L("Debug"),
        LogLevel.Information => L("Information"),
        LogLevel.Warning => L("Warning"),
        LogLevel.Error => L("Error"),
        LogLevel.Critical => L("Critical"),
        LogLevel.None => L("None"),
        _ => level.ToString(),
    };

    /// <summary>The word of an Asset Browser layout in its header menu.</summary>
    /// <param name="mode">The layout to name.</param>
    /// <returns>The authored English word.</returns>
    public static string Name(AssetBrowserViewMode mode) => mode switch
    {
        AssetBrowserViewMode.Tree => L("Tree"),
        AssetBrowserViewMode.Split => L("Split"),
        AssetBrowserViewMode.Grid => L("Grid"),
        AssetBrowserViewMode.Details => L("Details"),
        _ => mode.ToString(),
    };

    /// <summary>The name of a lighting debug view in the Scene toolbar's View menu.</summary>
    /// <param name="view">The view to name.</param>
    /// <returns>The authored English words.</returns>
    public static string Name(LightingDebugView view) => view switch
    {
        LightingDebugView.None => L("None"),
        LightingDebugView.Cascades => L("Shadow cascades"),
        LightingDebugView.AmbientOcclusion => L("Ambient occlusion"),
        LightingDebugView.Reflections => L("Reflections"),
        LightingDebugView.Irradiance => L("Irradiance"),
        LightingDebugView.Normals => L("Normals"),
        LightingDebugView.Motion => L("Motion"),
        _ => view.ToString(),
    };

    /// <summary>The word of a scene test's status in the Test Runner.</summary>
    /// <param name="status">The status to name.</param>
    /// <returns>The authored English word.</returns>
    public static string Name(SceneTestStatus status) => status switch
    {
        SceneTestStatus.NotRun => L("NotRun"),
        SceneTestStatus.Passed => L("Passed"),
        SceneTestStatus.Failed => L("Failed"),
        _ => status.ToString(),
    };

    /// <summary>The word of a build profile's target in the Build Profiles panel.</summary>
    /// <param name="target">The target to name.</param>
    /// <returns>The authored English word.</returns>
    public static string Name(BuildTarget target) => target switch
    {
        BuildTarget.Client => L("Client"),
        BuildTarget.Server => L("Server"),
        _ => target.ToString(),
    };
}
