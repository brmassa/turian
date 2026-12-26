namespace Turian.Tests;

/// <summary>
/// Drags a material asset over the Scene view and the Scene Tree: a render-time preview on the hovered submesh, then one
/// undoable assignment, and the cases that must change nothing.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class SceneViewportMaterialDropTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    readonly VulkanFixture fixture = fixture.WithoutSpreadingLight();

    static readonly Vector2 outside = new(-1f);
    static readonly Vector2 sky = new(480f, 500f);

    /// <summary>The floor's two triangles, a pixel on each, and a material entry to drag.</summary>
    sealed class Scene : IDisposable
    {
        readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("turian-material-drop-");
        readonly MaterialAsset material = new() { Id = Guid.NewGuid(), BaseColorFactor = new Vector4(1f, 0f, 1f, 1f) };

        internal Scene(VulkanFixture fixture)
        {
            H = new SceneViewportAssetDropTests.Harness(fixture);
            SurfaceProgramRenderTests.RegisterMaterial(H.Database, directory, material);
            Model = H.Floor.GetComponent<ModelComponent>()!;
            Model.Model = new AssetReference<ModelAsset>(H.SplitId);
            Entry = new AssetEntry(Path.Combine(directory.FullName, "Mat.material"), false, material, directory.FullName);
            H.Frame();
            Baseline = H.Pixels();
            var picker = new SceneSurfacePicker(id => new ModelAsset { Id = id }.ReadGeometry(H.Database));
            var size = new Vector2(H.Viewer.Width, H.Viewer.Height);
            var found = new Dictionary<int, Vector2>();
            for (var y = 150; y < 400; y += 10)
            {
                for (var x = 300; x < 700; x += 10)
                {
                    var ray = CameraMath.ScreenPointToRay(H.Viewer.Camera, new Vector2(x, y), size)!.Value;
                    if (picker.Pick(H.Root, ray) is { Component: ModelComponent } hit)
                    {
                        found.TryAdd(hit.SubMesh, new Vector2(x, y));
                    }
                }
            }

            First = found[0];
            Second = found[1];
        }

        internal SceneViewportAssetDropTests.Harness H { get; }
        internal ModelComponent Model { get; }
        internal AssetEntry Entry { get; }
        internal byte[] Baseline { get; }
        internal Vector2 First { get; }
        internal Vector2 Second { get; }

        /// <summary>The colour of the latest frame at a pixel.</summary>
        internal byte[] At(Vector2 pixel, byte[]? frame = null) =>
            frame is null ? PixelOf(H.Pixels(), pixel) : PixelOf(frame, pixel);

        byte[] PixelOf(byte[] frame, Vector2 pixel) =>
            frame.AsSpan((((int)pixel.Y * (int)H.Viewer.Width) + (int)pixel.X) * 4, 4).ToArray();

        internal bool CanTreeDrop(object payload) => (bool)Panel("CanDrop").Invoke(H.TreePanel, [payload])!;

        internal void TreeDrop(TreeItem row, object payload) => Panel("Drop").Invoke(H.TreePanel, [row, payload, 0.5f]);

        static MethodInfo Panel(string name) =>
            typeof(SceneTreePanel).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        public void Dispose()
        {
            H.Dispose();
            MaterialAsset.InvalidateCacheEntry(material.Id);
            directory.Delete(recursive: true);
        }
    }

    static void AssertUntouched(Scene s)
    {
        Assert.Empty(s.Model.Materials);
        Assert.False(s.H.Undo.CanUndo);
        Assert.False(s.H.Scene.IsModified);
        Assert.Null(s.H.Inspector.SelectedNode);
        Assert.Null(s.H.Viewer.MaterialOverride);
    }

    /// <summary>Hovering previews the material on the hit submesh only, touches nothing, and leaving restores the picture.</summary>
    [Fact]
    public void HoverPreviewsTheHitSubmeshWithoutTouchingTheScene()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        s.H.BeginDrag(s.Entry);

        s.H.Move(s.First);

        var swap = s.H.Viewer.MaterialOverride!.Value;
        Assert.Same(s.Model, swap.Component);
        Assert.Equal(0, swap.SubMesh);
        Assert.NotEqual(s.At(s.First, s.Baseline), s.At(s.First));
        Assert.Equal(s.At(s.Second, s.Baseline), s.At(s.Second));
        Assert.Empty(s.Model.Materials);
        Assert.False(s.H.Undo.CanUndo);
        Assert.False(s.H.Scene.IsModified);
        Assert.Null(s.H.Inspector.SelectedNode);

        s.H.Move(outside);

        Assert.Null(s.H.Viewer.MaterialOverride);
        Assert.Equal(s.Baseline, s.H.Pixels());
    }

    /// <summary>Holding Alt previews the material on every submesh.</summary>
    [Fact]
    public void AltPreviewsEverySubmesh()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        s.H.Input.IsKeyDown(GKey.LeftAlt).Returns(true);
        s.H.BeginDrag(s.Entry);

        s.H.Move(s.First);

        Assert.Equal(-1, s.H.Viewer.MaterialOverride!.Value.SubMesh);
        Assert.NotEqual(s.At(s.Second, s.Baseline), s.At(s.Second));
    }

    /// <summary>Dropping assigns the hit slot as one undo step, leaves the selection alone, and redo reapplies it.</summary>
    [Fact]
    public void DropAssignsOnlyTheHitSlotAsOneUndoStep()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);

        s.H.DragOnto(s.Entry, s.Second);

        Assert.Equal(2, s.Model.Materials.Count);
        Assert.Null(s.Model.Materials[0]);
        Assert.Equal(s.Model.Materials[1]!.AssetId, ((MaterialAsset)s.Entry.AssetMetadata!).Id);
        Assert.Equal("Assign Material", s.H.Undo.UndoLabel);
        Assert.True(s.H.Scene.IsModified);
        Assert.Null(s.H.Inspector.SelectedNode);
        Assert.Null(s.H.Viewer.MaterialOverride);
        s.H.Undo.Undo();
        Assert.Empty(s.Model.Materials);
        Assert.False(s.H.Undo.CanUndo);
        s.H.Undo.Redo();
        Assert.Equal(2, s.Model.Materials.Count);
    }

    /// <summary>Dropping with Alt held assigns every slot.</summary>
    [Fact]
    public void AltDropAssignsEverySlot()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        s.H.Input.IsKeyDown(GKey.LeftAlt).Returns(true);

        s.H.DragOnto(s.Entry, s.First);

        Assert.Equal(2, s.Model.Materials.Count);
        Assert.All(s.Model.Materials, static reference => Assert.NotNull(reference));
    }

    /// <summary>Empty space, a locked node and a running play session accept nothing and change nothing.</summary>
    [Theory]
    [InlineData("sky")]
    [InlineData("locked")]
    [InlineData("play")]
    public void RefusedDropsChangeNothing(string case_)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        switch (case_)
        {
            case "locked":
                s.H.View.View.SetLocked(s.H.Floor, true);
                break;
            case "play":
                typeof(PlayModeService).GetProperty(nameof(PlayModeService.State))!.SetValue(s.H.Play, PlayState.Playing);
                break;
        }

        s.H.BeginDrag(s.Entry);
        s.H.Move(case_ == "sky" ? sky : s.First);
        Assert.Null(s.H.Viewer.MaterialOverride);
        s.H.Release();
        s.H.Frame();

        AssertUntouched(s);
    }

    /// <summary>A payload that also carries a model is a model drop: a model preview, no material preview.</summary>
    [Fact]
    public void ModelInThePayloadMakesItAModelDrop()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        s.H.BeginDrag(SceneViewportAssetDropTests.Harness.Payload(s.Entry, s.H.BoxEntry));

        s.H.Move(s.First);

        Assert.Null(s.H.Viewer.MaterialOverride);
        Assert.NotNull(s.H.Viewer.PreviewRoot);
    }

    /// <summary>A material dropped on a Scene Tree row goes on every slot of the node's own models in one undo step.</summary>
    [Fact]
    public void TreeRowDropAssignsEverySlotOfTheNode()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        var rows = s.H.OpenSceneTree();
        var payload = SceneViewportAssetDropTests.Harness.Payload(s.Entry);

        Assert.True(s.CanTreeDrop(payload));
        s.TreeDrop(rows().First(static row => row.Tag is Node { Name: "Floor" }), payload);
        s.H.Frame();

        Assert.Equal(2, s.Model.Materials.Count);
        Assert.Equal("Assign Material", s.H.Undo.UndoLabel);
        Assert.Null(s.H.Inspector.SelectedNode);
        s.H.Undo.Undo();
        Assert.Empty(s.Model.Materials);
    }

    /// <summary>A row without a model and a locked row refuse a dropped material.</summary>
    [Fact]
    public void TreeRowDropRefusesWhereNothingCanBeAssigned()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var s = new Scene(fixture);
        var rows = s.H.OpenSceneTree();
        var payload = SceneViewportAssetDropTests.Harness.Payload(s.Entry);

        s.TreeDrop(rows().First(static row => row.Tag is Node { Name: "Light" }), payload);
        s.H.View.View.SetLocked(s.H.Floor, true);
        s.TreeDrop(rows().First(static row => row.Tag is Node { Name: "Floor" }), payload);
        s.H.View.View.SetLocked(s.H.Floor, false);
        s.H.Frame();

        AssertUntouched(s);
    }
}
