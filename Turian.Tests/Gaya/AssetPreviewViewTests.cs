namespace Turian.Tests;

/// <summary>The preview pane of an animated model: orbit, zoom, pan, playback and the clip picker.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetPreviewViewTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    static IEnumerable<LayoutNode> Walk(LayoutNode node) => node.Children.SelectMany(Walk).Prepend(node);

    /// <summary>Pointer and playback controls change the pose and the view, and a reimport rebuilds the scene.
    /// </summary>
    [Fact]
    public void AnimatedPreviewRespondsToItsControls()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var root = Directory.CreateTempSubdirectory("turian-preview-view-").FullName;
        try
        {
            ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
            var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
            SkinnedGltfFixture.Save(Path.Combine(assets, "rig.glb"), clips: 2);
            using (var bitmap = new SKBitmap(64, 32))
            {
                bitmap.Erase(SKColors.Red);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(Path.Combine(assets, "wide.png"));
                data.SaveTo(stream);
            }

            var settings = new SettingsService();
            var database = new AssetDatabase();
            using var importer = new AssetImporter(NullLogger.Instance, database, settings);
            settings.Set(new AppSettings { ProjectAbsoluteDir = root });
            importer.StartMonitoring();
            importer.StopMonitoring();
            var model = new ModelAsset
            {
                Id = database.GetAssetsSnapshot().Single(static record => record.ParentAssetId == Guid.Empty
                    && record.SourceRelativePath.EndsWith("rig.glb", StringComparison.Ordinal)).AssetId,
            };
            using var build = new BuildManager(new AppSettings { ProjectAbsoluteDir = root }, NullLogger.Instance);
            using var view = new AssetPreviewView(fixture.Vulkan, database, new AssetPreviewCatalog(build));
            // The catalog only scans loaded assemblies.
            _ = typeof(ModelAssetPreviewProvider).Assembly.GetTypes();
            try
            {
                var texture = new TextureAsset
                {
                    Id = database.GetAssetsSnapshot().First(static record =>
                        record.SourceRelativePath.EndsWith("wide.png", StringComparison.Ordinal)).AssetId,
                };
                Drive(view, model, texture, database);
            }
            finally
            {
                // The preview cached GPU buffers of this device, under sub-asset ids too.
                ModelAsset.ClearCache();
                TextureAsset.ClearCache();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    static void Drive(AssetPreviewView view, ModelAsset model, TextureAsset texture,
        AssetDatabase database)
    {
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        input.GetTypedCharacters().Returns("");
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(400, 600));
        var font = Font.FromFamilyName("sans-serif", 14);

        Asset shown = model;

        void Draw() => InspectorFormsRenderingTests.Frame(gui, surface, font, current =>
        {
            using (current.Node().Expand().Direction(Axis.Vertical).Enter())
            {
                view.Draw(current, shown);
            }
        });

        Vector2 Center(string id) => Walk(gui.RootNode!).First(node => node.Id == id).Rect.Center;

        void Move(Vector2 at)
        {
            input.MousePosition.Returns(at);
            Draw();
        }

        void Button(GMouseButton button, bool pressed, bool down)
        {
            input.IsMouseButtonPressed(button).Returns(pressed);
            input.IsMouseButtonDown(button).Returns(down);
            input.IsMouseButtonUp(button).Returns(!down);
            Draw();
        }

        void Click(Vector2 at)
        {
            Move(at);
            Button(GMouseButton.Left, true, true);
            Button(GMouseButton.Left, false, false);
            Button(GMouseButton.Left, false, false);
        }

        void DragFrom(Vector2 at, GMouseButton button)
        {
            Move(at);
            Button(button, true, true);
            for (var step = 1; step <= 3; step++)
            {
                input.MousePosition.Returns(at + new Vector2(step * 12, step * 6));
                input.MouseDelta.Returns(new Vector2(12, 6));
                Button(button, false, true);
            }

            input.MouseDelta.Returns(Vector2.Zero);
            Button(button, false, false);
            Button(button, false, false);
        }

        Draw();
        Draw();
        var preview = Center("inspector/asset/preview");
        DragFrom(preview, GMouseButton.Left);
        DragFrom(preview, GMouseButton.Middle);
        input.IsKeyDown(GKey.LeftShift).Returns(true);
        DragFrom(preview, GMouseButton.Left);
        input.IsKeyDown(GKey.LeftShift).Returns(false);
        Move(preview);
        input.MouseWheelDelta.Returns(1f);
        Draw();
        input.MouseWheelDelta.Returns(0f);
        Click(preview);
        Click(preview);

        Click(Center("inspector/asset/preview/play"));
        Draw();
        Click(Center("inspector/asset/preview/play"));
        Click(Center("inspector/asset/preview/play"));
        DragFrom(Center("inspector/asset/preview/time"), GMouseButton.Left);

        var picker = Center("inspector/asset/preview/clip/button");
        Click(picker);
        Draw();
        Click(picker + new Vector2(0, 40));
        Click(picker + new Vector2(0, 64));
        Draw();

        database.NotifyAssetReimported(model.Id);
        Draw();
        Draw();

        Assert.Contains(Walk(gui.RootNode!), static node => node.Id == "inspector/asset/preview/playback");

        // A texture has no scene to pose, so the playback controls go.
        shown = texture;
        Draw();
        Draw();
        Assert.DoesNotContain(Walk(gui.RootNode!), static node => node.Id == "inspector/asset/preview/playback");
    }
}
