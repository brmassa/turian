namespace Gaya.Plugin.Turian;

/// <summary>
/// Applies the Game view's play mode when Play starts and stops: Focused shows and focuses the Game panel, Maximized
/// also maximizes it once a session is running and restores it when the session ends, Unfocused leaves the panels alone.
/// </summary>
sealed class GamePlayFocus(IShellHost shell, IFocusTracker focus, GameViewSettings settings)
{
    bool maximizedByPlay;
    bool maximizePending;
    bool processSeenActive;

    /// <summary>Follows the in-process session on the UI thread: Playing applies a pending maximize, Stopped restores.</summary>
    /// <param name="playMode">The in-process session service.</param>
    public void Attach(PlayModeService playMode)
    {
        playMode.StateChanged += state =>
        {
            if (state == PlayState.Playing)
            {
                ApplyPending();
            }
            else if (state == PlayState.Stopped)
            {
                Stopped();
            }
        };
    }

    /// <summary>Shows and focuses the Game panel per the play mode; a Maximized start only queues the maximize.</summary>
    /// <param name="starting">True when this toggle starts a session rather than stopping one.</param>
    public void Focus(bool starting)
    {
        if (starting)
        {
            processSeenActive = false;
            maximizePending = false;
        }

        if (settings.PlayMode == GamePlayMode.Unfocused)
        {
            return;
        }

        shell.ShowPanel(GayaPlugin.GamePanelId);
        focus.Focus(GayaPlugin.GamePanelId);
        maximizePending = starting && settings.PlayMode == GamePlayMode.Maximized;
    }

    /// <summary>Per drawn frame on the UI thread: a child session going active applies the maximize, ending restores.</summary>
    /// <param name="processActive">Whether the child-process session is active now.</param>
    public void Update(bool processActive)
    {
        if (processActive)
        {
            processSeenActive = true;
            ApplyPending();
        }
        else if (processSeenActive)
        {
            processSeenActive = false;
            Stopped();
        }
    }

    /// <summary>Clears any pending maximize and restores the layout when this session maximized the Game panel.</summary>
    public void Stopped()
    {
        maximizePending = false;
        if (maximizedByPlay && shell.MaximizedPanelId == GayaPlugin.GamePanelId)
        {
            shell.SetMaximizedPanel(null);
        }

        maximizedByPlay = false;
    }

    /// <summary>Maximizes the Game panel when a maximize is pending, remembering whether this session did it.</summary>
    void ApplyPending()
    {
        if (!maximizePending)
        {
            return;
        }

        maximizePending = false;
        var already = shell.MaximizedPanelId == GayaPlugin.GamePanelId;
        shell.SetMaximizedPanel(GayaPlugin.GamePanelId);
        maximizedByPlay = !already && shell.MaximizedPanelId == GayaPlugin.GamePanelId;
    }
}
