namespace Gaya.Plugin.Turian;

/// <summary>
/// What the player sees in one scene tab: that scene's primary camera while stopped, the running session once Play
/// started from this tab. Another tab's Game panel only names the tab the game plays in. All rendering lives in
/// <see cref="GameViewport"/>; the panel is the dock tab around it.
/// </summary>
sealed partial class GamePanel(GameViewport viewport, IDocument document, PlayingDocument playing,
    PlayModeService playMode, StudioLocalization localization, GameViewSettings? settings = null,
    GameViewPresetCatalog? catalog = null, IEditorSettings? editorSettings = null)
    : IPanel, ISuspendablePanel, IDisposable
{
    readonly GameToolbar toolbar = new(viewport, localization, settings, catalog,
        () => editorSettings?.NotifyChanged(GameViewSettings.PageId));

    bool suspendDeferred;
    bool watching;

    /// <summary>The "playing in" message while another tab owns the running game, otherwise null.</summary>
    internal string? PlaceholderText => playing.IsPlayingElsewhere(document.Id)
        ? string.Format(CultureInfo.CurrentCulture, localization.T("Playing in {0}"), playing.Title)
        : null;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        suspendDeferred = false;
        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (PlaceholderText is { } text)
            {
                using (gui.Node(-1, -1, "game/playingElsewhere").Expand().AlignContentX(0.5f).AlignContentY(0.5f).Enter())
                {
                    gui.DrawText(text, ThemeTokens.Current.Text(12), ThemeTokens.Current.InkDim);
                }

                return;
            }

            toolbar.Render(gui);

            // The viewport fits, maps input and clips within this node, which is the panel below the toolbar.
            using (gui.Node().Expand().Enter())
            {
                gui.ClipContent();
                viewport.Render(gui);
            }
        }
    }

    /// <summary>
    /// Releases the viewport's render target, except while the game plays in this tab: that one keeps rendering, and is
    /// released when play ends.
    /// </summary>
    public void Suspend()
    {
        if (playing.IsPlayingIn(document.Id))
        {
            suspendDeferred = true;
            if (!watching)
            {
                watching = true;
                playing.Changed += OnPlayingChanged;
                playMode.StateChanged += OnPlayStateChanged;
            }

            return;
        }

        viewport.Suspend();
    }

    void OnPlayingChanged()
    {
        if (playing.IsPlayingIn(document.Id))
        {
            return;
        }

        playing.Changed -= OnPlayingChanged;
        watching = false;
        if (suspendDeferred)
        {
            suspendDeferred = false;
            viewport.Suspend();
        }
    }

    void OnPlayStateChanged(PlayState state)
    {
        if (state == PlayState.Stopped)
        {
            OnPlayingChanged();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        playing.Changed -= OnPlayingChanged;
        playMode.StateChanged -= OnPlayStateChanged;
        viewport.Dispose();
    }
}
