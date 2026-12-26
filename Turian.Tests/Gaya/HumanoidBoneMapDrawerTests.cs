namespace Turian.Tests;

/// <summary>Checks the choices the humanoid bone map offers and that it draws.</summary>
[Collection(SerialTests.Name)]
public sealed class HumanoidBoneMapDrawerTests
{
    static readonly SkeletonAsset skeleton = AnimationTestRigs.Skeleton(
        ["Hips", "Spine", "Head", "Extra"], [-1, 0, 1, 0]);

    /// <summary>A row offers the guess, none and every node, keeping a stored name the model lost.</summary>
    [Fact]
    public void ChoicesAndMapEdits()
    {
        var drawer = new HumanoidBoneMapDrawer(static _ => skeleton, new StudioLocalization());
        var map = HumanoidBoneMapDrawer.With([], HumanoidBone.Head, "gone");
        map = HumanoidBoneMapDrawer.With(map, HumanoidBone.Hips, string.Empty);

        var (labels, values) = drawer.Choices(skeleton, map, HumanoidBone.Head, 2);
        var (none, _) = drawer.Choices(skeleton, map, HumanoidBone.Hips, -1);

        Assert.Equal([null, "", "Hips", "Spine", "Head", "Extra", "gone"], values);
        Assert.Equal(["Automatic (Head)", "None", "Hips", "Spine", "Head", "Extra", "gone (missing)"], labels);
        Assert.Equal("Automatic (None)", none[0]);
        Assert.Equal([HumanoidBone.Hips, HumanoidBone.Head], map.Select(static item => item.Bone));
        Assert.Equal([HumanoidBone.Hips],
            HumanoidBoneMapDrawer.With(map, HumanoidBone.Head, null).Select(static item => item.Bone));
    }

    /// <summary>Required parts without a node are marked, finger rows start folded, and no skeleton draws no rows.</summary>
    [Fact]
    public void DrawsRowsForTheSkeleton()
    {
        var settings = new ModelImportSettings
        {
            BoneMap = [new() { Bone = HumanoidBone.Neck, Node = "Extra" }],
        };
        var field = InspectorForms.Build(settings).Sections[0].Fields
            .Single(static item => item.Name == nameof(ModelImportSettings.BoneMap));
        Assert.True(HumanoidBoneMapDrawer.Handles(field));
        var shown = (SkeletonAsset?)skeleton;
        var drawer = new HumanoidBoneMapDrawer(_ => shown, new StudioLocalization());
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        input.GetTypedCharacters().Returns("");
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(800, 2000));
        var font = Font.FromFamilyName("sans-serif", 14);
        void Draw() => InspectorFormsRenderingTests.Frame(gui, surface, font, current =>
        {
            using (current.Node().Expand().Direction(Axis.Vertical).Enter())
            {
                drawer.Draw(current, field, "map", new FormRenderContext());
            }
        });
        IEnumerable<LayoutNode> Walk(LayoutNode node) => node.Children.SelectMany(Walk).Prepend(node);
        bool Drawn(string id) => Walk(gui.RootNode!).Any(node => node.Id == id);

        Draw();
        Assert.True(Drawn("map/Hips"));
        Assert.True(Drawn("map/RightToes"));
        Assert.False(Drawn("map/LeftThumb1"));

        input.MousePosition.Returns(Walk(gui.RootNode!).Single(static node => node.Id == "map/group5").Children[0]
            .Rect.Center);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        Draw();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        Draw();
        Assert.True(Drawn("map/LeftThumb1"));

        DropdownPicker.PickAnother(gui, input, "map/Hips/node/button", Draw);
        Assert.Contains(settings.BoneMap, static item => item.Bone == HumanoidBone.Hips && item.Node == "Hips");

        shown = null;
        Draw();
        Assert.False(Drawn("map/Hips"));
        var written = false;
        InspectorFormsRenderingTests.Frame(gui, surface, font, current =>
            written = drawer.DrawValue(current, field, "value", new FormRenderContext()));
        Assert.True(written);
        Assert.Equal(2, settings.BoneMap.Count);
    }
}
