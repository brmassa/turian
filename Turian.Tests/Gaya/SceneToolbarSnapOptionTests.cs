namespace Turian.Tests;

/// <summary>Checks the surface snapping options in the snapping popup and the Transform menu.</summary>
public sealed class SceneToolbarSnapOptionTests
{
    /// <summary>Each checkbox in the popup flips its own option, persists it, and sits inside the popup.</summary>
    [Theory]
    [InlineData("surface")]
    [InlineData("align")]
    [InlineData("parent")]
    public void PopupCheckboxesToggleTheirOptions(string option)
    {
        using var host = new SceneToolbarHarness();
        var tools = host.Settings.Tools;
        host.Click("scene/toolbar/snapOptions");
        var popup = host.Find("scene/options").Rect;
        foreach (var id in new[] { "surface", "align", "parent", "move", "rotate", "scale" })
        {
            var row = host.Find("scene/options/" + id).Rect;
            Assert.True(row.Y >= popup.Y && row.BottomRight.Y <= popup.BottomRight.Y, $"{id} is outside the popup");
        }

        host.Click("scene/options/check/" + option);

        Assert.Equal(option != "surface", tools.SurfaceSnap);
        Assert.Equal(option != "align", tools.AlignToSurface);
        Assert.Equal(option != "parent", tools.ParentToSurface);
        host.Settings.Store!.Received().NotifyChanged("gaya.turian.sceneTransform");
    }

    /// <summary>The Transform menu lists the three options right after Snapping, and clicking one flips it.</summary>
    [Fact]
    public void TransformMenuListsTheSurfaceOptions()
    {
        using var host = new SceneToolbarHarness();
        var tools = host.Settings.Tools;

        host.Click("scene/toolbar/Transform");
        host.Click(MenuItem(host, 2));
        host.Click("scene/toolbar/Transform");
        host.Click(MenuItem(host, 3));
        host.Click("scene/toolbar/Transform");
        host.Click(MenuItem(host, 4));

        Assert.False(tools.SurfaceSnap);
        Assert.False(tools.AlignToSurface);
        Assert.False(tools.ParentToSurface);
        Assert.True(tools.SnapEnabled);
    }

    /// <summary>The View menu's debug view submenu changes what the Scene view shows.</summary>
    [Fact]
    public void ViewMenuSelectsTheDebugView()
    {
        using var host = new SceneToolbarHarness();

        foreach (var view in new[] { LightingDebugView.Normals, LightingDebugView.None })
        {
            host.Click("scene/toolbar/View");
            host.Click(MenuItem(host, 11));
            host.Click(host.Nodes().Single(node =>
                node.Id.Contains("/Debug view/", StringComparison.Ordinal)
                && node.Id.EndsWith("/i" + (int)view)).Id);

            Assert.Equal(view, host.Viewport.DebugView);
        }
    }

    static string MenuItem(SceneToolbarHarness host, int index) => host.Nodes().Single(node =>
        node.Id.Contains("/menubar/", StringComparison.Ordinal) && node.Id.EndsWith("/i" + index)).Id;
}
