namespace Turian.Tests;

/// <summary>The Game view's pointer mapping, fitting from settings, settings defaults and Play-mode focus behavior.</summary>
public sealed class GameViewTargetTests
{
    const float Tolerance = 1e-3f;

    /// <summary>Free fills the panel at its own size and maps panel points one to one.</summary>
    [Fact]
    public void FreePresetMapsThePanelOneToOne()
    {
        var frame = GameViewport.Fit(new GameViewSettings(), new Vector2(800f, 600f), 0f);

        Assert.Equal(new Int2(800, 600), frame.RenderSize);
        Assert.True(GameViewport.TryMapPointer(frame, new Vector2(10f, 20f), out var render));
        Assert.Equal(10f, render.X, Tolerance);
        Assert.Equal(20f, render.Y, Tolerance);
    }

    /// <summary>A pointer in the letterbox is not forwarded; one inside maps to render pixels.</summary>
    [Fact]
    public void PointerOutsideTheDisplayIsNotForwarded()
    {
        var settings = new GameViewSettings { PresetId = "res-1920x1080" };
        var frame = GameViewport.Fit(settings, new Vector2(960f, 800f), 0f);

        Assert.Equal(new Int2(1920, 1080), frame.RenderSize);
        Assert.Equal(0.5f, frame.Scale, Tolerance);
        Assert.False(GameViewport.TryMapPointer(frame, new Vector2(100f, 10f), out _));
        Assert.True(GameViewport.TryMapPointer(frame, new Vector2(480f, 400f), out var center));
        Assert.Equal(960f, center.X, Tolerance);
        Assert.Equal(540f, center.Y, Tolerance);
    }

    /// <summary>The device bezel margin shifts the display and the mapping with it.</summary>
    [Fact]
    public void BezelMarginOffsetsTheMapping()
    {
        var settings = new GameViewSettings { PresetId = "res-1280x720" };
        var frame = GameViewport.Fit(settings, new Vector2(660f, 380f), 10f);

        Assert.True(GameViewport.TryMapPointer(frame, new Vector2(frame.Display.X, frame.Display.Y), out var origin));
        Assert.Equal(0f, origin.X, Tolerance);
        Assert.Equal(0f, origin.Y, Tolerance);
        Assert.False(GameViewport.TryMapPointer(frame, new Vector2(frame.Display.X - 1f, frame.Display.Y), out _));
    }

    /// <summary>An explicit scale replaces fitting.</summary>
    [Fact]
    public void ExplicitScaleOverridesFit()
    {
        var settings = new GameViewSettings { PresetId = "res-1280x720", FitToScreen = false, Scale = 0.25f };
        var frame = GameViewport.Fit(settings, new Vector2(2000f, 2000f), 0f);

        Assert.Equal(0.25f, frame.Scale, Tolerance);
        Assert.Equal(320f, frame.Display.W, Tolerance);
    }

    /// <summary>The defaults are the free aspect, fitted, with overlays on and Play focusing the panel.</summary>
    [Fact]
    public void SettingsDefaults()
    {
        var settings = new GameViewSettings();

        Assert.Equal("free", settings.PresetId);
        Assert.Equal(GameViewOrientation.Portrait, settings.Orientation);
        Assert.True(settings.FitToScreen);
        Assert.Equal(1f, settings.Scale, Tolerance);
        Assert.True(settings.ShowSafeArea);
        Assert.True(settings.ShowDeviceFrame);
        Assert.Equal(GamePlayMode.Focused, settings.PlayMode);
        Assert.Equal("gaya.turian.gameView", GameViewSettings.PageId);
    }

    static (GamePlayFocus Focus, IShellHost Shell, Func<string?> Maximized) Focus(GamePlayMode mode,
        string? initiallyMaximized = null)
    {
        var shell = Substitute.For<IShellHost>();
        var maximized = initiallyMaximized;
        shell.MaximizedPanelId.Returns(_ => maximized);
        shell.When(host => host.SetMaximizedPanel(Arg.Any<string?>())).Do(call => maximized = call.Arg<string?>());
        var focus = new GamePlayFocus(shell, Substitute.For<IFocusTracker>(), new GameViewSettings { PlayMode = mode });
        return (focus, shell, () => maximized);
    }

    /// <summary>Focused shows the panel and leaves the layout alone.</summary>
    [Fact]
    public void FocusedShowsWithoutMaximizing()
    {
        var (focus, shell, maximized) = Focus(GamePlayMode.Focused);

        focus.Focus(starting: true);

        shell.Received().ShowPanel(GayaPlugin.GamePanelId);
        Assert.Null(maximized());
    }

    /// <summary>Unfocused neither shows nor focuses the panel.</summary>
    [Fact]
    public void UnfocusedLeavesThePanelsAlone()
    {
        var (focus, shell, maximized) = Focus(GamePlayMode.Unfocused);

        focus.Focus(starting: true);

        shell.DidNotReceive().ShowPanel(Arg.Any<string>());
        Assert.Null(maximized());
    }
    /// <summary>A Maximized start only queues the maximize: a child start that never becomes active never maximizes.</summary>
    [Fact]
    public void FailedChildStartNeverMaximizes()
    {
        var (focus, _, maximized) = Focus(GamePlayMode.Maximized);

        focus.Focus(starting: true);
        Assert.Null(maximized());
        for (var frame = 0; frame < 5; frame++)
        {
            focus.Update(processActive: false);
        }

        Assert.Null(maximized());
    }

    /// <summary>An active child session maximizes the panel and its end restores the layout.</summary>
    [Fact]
    public void ChildSessionMaximizesWhenActiveAndRestoresWhenItEnds()
    {
        var (focus, _, maximized) = Focus(GamePlayMode.Maximized);
        focus.Focus(starting: true);

        focus.Update(processActive: false);
        Assert.Null(maximized());
        focus.Update(processActive: true);
        Assert.Equal(GayaPlugin.GamePanelId, maximized());
        focus.Update(processActive: false);

        Assert.Null(maximized());
    }

    /// <summary>A layout the user changed during Play is not undone when the session stops.</summary>
    [Fact]
    public void UserUnmaximizeDuringPlayIsKept()
    {
        var (focus, shell, maximized) = Focus(GamePlayMode.Maximized);
        focus.Focus(starting: true);
        focus.Update(processActive: true);

        shell.SetMaximizedPanel("other");
        focus.Update(processActive: false);

        Assert.Equal("other", maximized());
    }

    /// <summary>A panel the user maximized before Play stays maximized after the session stops.</summary>
    [Fact]
    public void MaximizeBeforePlayIsKeptAfterStop()
    {
        var (focus, _, maximized) = Focus(GamePlayMode.Maximized, initiallyMaximized: GayaPlugin.GamePanelId);
        focus.Focus(starting: true);
        focus.Update(processActive: true);
        focus.Update(processActive: false);

        Assert.Equal(GayaPlugin.GamePanelId, maximized());
    }

    /// <summary>An in-process session maximizes when it reaches Playing and restores when it stops.</summary>
    [Fact]
    public void InProcessSessionMaximizesOnPlaying()
    {
        var (focus, _, maximized) = Focus(GamePlayMode.Maximized);
        var host = Substitute.For<IPlaySceneHost>();
        host.CurrentSceneRoot.Returns(new Node());
        using var services = new ServiceCollection().BuildServiceProvider();
        var playMode = new PlayModeService(host, new AssetDatabase(), services, NullLogger.Instance);
        focus.Attach(playMode);

        focus.Focus(starting: true);
        Assert.Null(maximized());
        Assert.True(playMode.Start());
        Assert.Equal(GayaPlugin.GamePanelId, maximized());
        playMode.Stop();

        Assert.Null(maximized());
    }
}
