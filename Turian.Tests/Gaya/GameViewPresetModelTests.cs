namespace Turian.Tests;

/// <summary>Checks landscape insets, cutouts, low pixel density and project preset assets of the Game view.</summary>
public sealed class GameViewPresetModelTests
{
    const float Tolerance = 0.01f;
    static readonly Vector2 Panel = new(1000, 1000);

    /// <summary>Landscape insets replace the turned portrait ones; without them the turn applies.</summary>
    [Fact]
    public void LandscapeInsetsOverrideOrFallBack()
    {
        var punch = GameViewPresets.Find("phone-punch");
        Assert.Equal(new SafeAreaInsets(0, 0, 110, 48), GameViewLayout.Compute(Panel, punch, GameViewOrientation.LandscapeRight, null).SafeArea);
        Assert.Equal(new SafeAreaInsets(0, 110, 0, 48), GameViewLayout.Compute(Panel, punch, GameViewOrientation.Portrait, null).SafeArea);
        var plain = punch with { LandscapeSafeArea = null };
        Assert.Equal(new SafeAreaInsets(48, 0, 110, 0), GameViewLayout.Compute(Panel, plain, GameViewOrientation.LandscapeRight, null).SafeArea);
    }

    /// <summary>The cutout turns clockwise with the frame and the corner radius stays put.</summary>
    [Fact]
    public void CutoutRotatesAndRadiusDoesNot()
    {
        var punch = GameViewPresets.Find("phone-punch");
        var portrait = GameViewLayout.Compute(Panel, punch, GameViewOrientation.Portrait, null);
        Assert.Equal(new GameViewCutout(502, 17, 76, 76, 38), portrait.Cutout);
        var landscape = GameViewLayout.Compute(Panel, punch, GameViewOrientation.LandscapeRight, 1f);
        Assert.Equal(new GameViewCutout(2400 - 17 - 76, 502, 76, 76, 38), landscape.Cutout);
        Assert.Equal(punch.CornerRadius, landscape.CornerRadius, Tolerance);
        var notch = GameViewLayout.Compute(Panel, GameViewPresets.Find("phone-notch"), GameViewOrientation.LandscapeRight, null).Cutout!.Value;
        Assert.Equal(2532f - 90f, notch.X, Tolerance);
        Assert.Equal(90f, notch.Width, Tolerance);
        Assert.Equal(628f, notch.Height, Tolerance);
        Assert.Null(GameViewLayout.Compute(Panel, GameViewPresets.Find("tablet-4-3"), GameViewOrientation.LandscapeRight, null).Cutout);
    }

    /// <summary>Low density halves render size, insets, cutout and radius for every kind and keeps the display.</summary>
    [Theory]
    [InlineData("free", 500, 500)]
    [InlineData("aspect-16-9", 500, 281)]
    [InlineData("res-1920x1080", 960, 540)]
    [InlineData("phone-punch", 540, 1200)]
    public void LowDensityHalvesRender(string id, int width, int height)
    {
        var preset = GameViewPresets.Find(id);
        var full = GameViewLayout.Compute(Panel, preset, GameViewOrientation.Portrait, null);
        var low = GameViewLayout.Compute(Panel, preset, GameViewOrientation.Portrait, null, lowDensity: true);
        Assert.Equal(new Int2(width, height), low.RenderSize);
        Assert.Equal(full.Display, low.Display);
        var origin = low.ToRender(new Vector2(low.Display.X + low.Display.W, low.Display.Y + low.Display.H));
        Assert.Equal(width, origin.X, Tolerance);
        Assert.Equal(height, origin.Y, Tolerance);
    }

    /// <summary>Low density scales insets, cutout and corner radius with the render size.</summary>
    [Fact]
    public void LowDensityScalesDeviceOverlays()
    {
        var low = GameViewLayout.Compute(Panel, GameViewPresets.Find("phone-punch"), GameViewOrientation.Portrait, null, true);
        Assert.Equal(new SafeAreaInsets(0, 55, 0, 24), low.SafeArea);
        Assert.Equal(new GameViewCutout(251, 8.5f, 38, 38, 19), low.Cutout);
        Assert.Equal(50f, low.CornerRadius, Tolerance);
        var tiny = GameViewLayout.Compute(Panel, GameViewPresets.Find("res-1280x720") with { Width = 1, Height = 1 },
            GameViewOrientation.Portrait, null, true);
        Assert.Equal(new Int2(1, 1), tiny.RenderSize);
    }

    /// <summary>An asset converts to a custom preset with an asset id and clamped sizes.</summary>
    [Fact]
    public void AssetConvertsToPreset()
    {
        var id = Guid.NewGuid();
        var asset = new GameViewPresetAsset
        {
            Width = 0,
            SafeAreaTop = 30,
            CornerRadius = 20,
            HasLandscapeSafeArea = true,
            LandscapeLeft = 7,
            HasCutout = true,
            CutoutX = 1,
            CutoutY = 2,
            CutoutWidth = 3,
            CutoutHeight = 4,
            CutoutRadius = 5,
        };
        var preset = asset.ToPreset(id, "Mine");
        Assert.Equal($"asset:{id}", preset.Id);
        Assert.Equal("Mine", preset.Name);
        Assert.True(preset.Custom);
        Assert.Equal(GameViewPresetKind.Device, preset.Kind);
        Assert.Equal(1, preset.Width);
        Assert.Equal(new SafeAreaInsets(0, 30, 0, 0), preset.SafeArea);
        Assert.Equal(new SafeAreaInsets(7, 0, 0, 0), preset.LandscapeSafeArea);
        Assert.Equal(new GameViewCutout(1, 2, 3, 4, 5), preset.Cutout);
        var aspect = new GameViewPresetAsset { Kind = GameViewPresetAssetKind.Aspect, SafeAreaTop = 9 }
            .ToPreset(id, "A");
        Assert.Equal(default, aspect.SafeArea);
        Assert.Null(aspect.Cutout);
    }

    /// <summary>All lists built-ins first, then project assets by name; Find resolves them and falls back to Free.</summary>
    [Fact]
    public void AllOrdersAssetsAndFindResolvesThem()
    {
        var dir = Directory.CreateTempSubdirectory("gameview-presets").FullName;
        try
        {
            var database = new AssetDatabase();
            var ids = new Dictionary<string, Guid>();
            foreach (var name in new[] { "zeta", "Alpha" })
            {
                var asset = new GameViewPresetAsset { Width = 100, Height = 200 };
                var path = Path.Combine(dir, name + ".dataasset");
                Serializer.Save(path, (DataAsset)asset);
                ids[name] = Guid.NewGuid();
                database.Assets[ids[name]] = new AssetRecord
                {
                    AssetId = ids[name],
                    ProjectRootPath = dir,
                    SourceRelativePath = name + ".dataasset",
                    DataAssetPayloadTypeId = TypeRegistry.GetIdOrThrow(typeof(GameViewPresetAsset)),
                };
            }

            var all = GameViewPresets.All(database);
            Assert.Equal(GameViewPresets.BuiltIn.Count + 2, all.Count);
            Assert.Equal(["Alpha", "zeta"], all.Skip(GameViewPresets.BuiltIn.Count).Select(static p => p.Name));
            Assert.Same(GameViewPresets.BuiltIn, GameViewPresets.All(null));
            Assert.Equal("zeta", GameViewPresets.Find($"asset:{ids["zeta"]}", all).Name);
            Assert.Same(GameViewPresets.Free, GameViewPresets.Find($"asset:{Guid.NewGuid()}", all));
            Assert.Same(GameViewPresets.Free, GameViewPresets.Find("asset:nope", all));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
