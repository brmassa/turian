namespace Gaya.Plugin.Turian;

sealed partial class GamePanel
{
    /// <summary>
    /// The tab strip holds only the "…" menu button; scale, Fit to Screen, orientation and Stats live in the
    /// panel's toolbar.
    /// </summary>
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        if (settings is null)
        {
            return;
        }

        if (MoreMenu(gui, context, settings, ThemeTokens.Current))
        {
            context.Services.GetRequiredService<IEditorSettings>().NotifyChanged(GameViewSettings.PageId);
        }
    }
}
