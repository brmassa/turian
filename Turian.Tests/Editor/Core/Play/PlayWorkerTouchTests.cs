using EnginePhase = Turian.Engine.Core.TouchPhase;

namespace Turian.Tests;

/// <summary>The touch extension of the Play worker's "input" control.</summary>
public sealed class PlayWorkerTouchTests
{
    /// <summary>Each phase has a fixed Button text, and unsupported phases have none.</summary>
    [Fact]
    public void FormatsTheSupportedPhases()
    {
        Assert.Equal("touch:began", PlayWorkerProtocol.FormatTouchButton(EnginePhase.Began));
        Assert.Equal("touch:moved", PlayWorkerProtocol.FormatTouchButton(EnginePhase.Moved));
        Assert.Equal("touch:ended", PlayWorkerProtocol.FormatTouchButton(EnginePhase.Ended));
        Assert.Null(PlayWorkerProtocol.FormatTouchButton(EnginePhase.Canceled));
    }

    /// <summary>Began, moved and ended controls drive the worker's touch list.</summary>
    [Fact]
    public void AppliesTouchControlsToTheInputSource()
    {
        var input = new BufferedInputSource { TouchEmulatesMouse = false };

        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:began", 3, 10f, 20f));
        Assert.Equal(EnginePhase.Began, Assert.Single(input.Touches).Phase);
        input.NewFrame();
        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:moved", 3, 15f, 25f));
        Assert.Equal(new Vector2(15f, 25f), Assert.Single(input.Touches).Position);
        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:ended", 3, null, null));
        Assert.Equal(EnginePhase.Ended, Assert.Single(input.Touches).Phase);
    }

    /// <summary>A mouse control is not a touch; an invalid touch is consumed without effect.</summary>
    [Fact]
    public void RejectsInvalidTouchesWithoutFallingBackToTheMouse()
    {
        var input = new BufferedInputSource();

        Assert.False(PlayWorkerProtocol.TryApplyTouch(input, "Left", 0, 1f, 1f));
        Assert.False(PlayWorkerProtocol.TryApplyTouch(input, null, 0, 1f, 1f));
        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:began", null, 1f, 1f));
        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:began", 1, null, 1f));
        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:moved", 1, float.NaN, 1f));
        Assert.True(PlayWorkerProtocol.TryApplyTouch(input, "touch:hover", 1, 1f, 1f));
        Assert.Empty(input.Touches);
    }
}
