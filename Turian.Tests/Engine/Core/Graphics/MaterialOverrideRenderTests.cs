namespace Turian.Tests;

/// <summary>
/// The render-time material swap the Scene view uses to preview a dragged material: it draws, sorts and batches with the
/// swapped material and leaves the component untouched. Skipped without a Vulkan device where one is needed.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class MaterialOverrideRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 32;
    const int center = (((size / 2) * size) + (size / 2)) * 4;

    static ModelComponent Pane(Node root, Model quad, float depth, params Guid[] materials)
    {
        var pane = new Node { Position = new Vector3(0, 0, depth), Scale = new Vector3(8), Parent = root };
        var model = new ModelComponent
        {
            ModelOverride = quad,
            Materials = [.. materials.Select(static id => new AssetReference<MaterialAsset>(id))],
        };
        pane.AddComponent(model);
        root.Children.Add(pane);
        return model;
    }

    static MaterialAsset Register(AssetDatabase database, DirectoryInfo directory, AlphaMode mode, Vector4 color) =>
        SurfaceProgramRenderTests.RegisterMaterial(database, directory,
            new MaterialAsset { Id = Guid.NewGuid(), AlphaMode = mode, BaseColorFactor = color });

    (byte B, byte G, byte R) Center(Node root, AssetDatabase database, MaterialOverride? swap)
    {
        using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size) { MaterialOverride = swap };
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return (pixels[center], pixels[center + 1], pixels[center + 2]);
    }

    /// <summary>The swap picks the slot it names, every slot for -1, and only for its own component.</summary>
    [Fact]
    public void ApplyMatchesTheComponentAndSlot()
    {
        var model = new ModelComponent();
        var other = new ModelComponent();
        var material = new AssetReference<MaterialAsset>(Guid.NewGuid());
        var own = new AssetReference<MaterialAsset>(Guid.NewGuid());
        model.Materials = [own, own];
        var list = new RenderList();

        list.Gather(new Node(), materialOverride: new MaterialOverride(model, 1, material));
        Assert.Same(own, list.MaterialFor(model, 0));
        Assert.Same(material, list.MaterialFor(model, 1));
        Assert.Null(list.MaterialFor(other, 1));

        list.Gather(new Node(), materialOverride: new MaterialOverride(model, -1, material));
        Assert.Same(material, list.MaterialFor(model, 0));
        Assert.Same(material, list.MaterialFor(model, 5));
        list.Gather(new Node());
        Assert.Same(own, list.MaterialFor(model, 0));
    }

    /// <summary>The swap changes the pixels, never the component, and clearing it restores the exact picture.</summary>
    [Fact]
    public void SwapRecolorsTheFrameWithoutTouchingTheComponent()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-override-render-");
        try
        {
            var database = new AssetDatabase();
            var red = Register(database, directory, AlphaMode.Opaque, new Vector4(1, 0, 0, 1));
            var root = new Node();
            var model = Pane(root, PreviewQuadMesh.Get(fixture.Vulkan), 4f);
            var swap = new MaterialOverride(model, -1, new AssetReference<MaterialAsset>(red.Id));

            var before = Center(root, database, null);
            var swapped = Center(root, database, swap);
            var after = Center(root, database, null);

            Assert.True(swapped.R > swapped.G + 8, $"expected red: R={swapped.R}, G={swapped.G}");
            Assert.Equal(before, after);
            Assert.NotEqual(before, swapped);
            Assert.Empty(model.Materials);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Two panes sharing the default material batch in one draw; swapping one splits them, so batching sees the swap.</summary>
    [Fact]
    public void SwapSplitsABatchByTheSwappedMaterial()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-override-batch-");
        try
        {
            var database = new AssetDatabase();
            var red = Register(database, directory, AlphaMode.Opaque, new Vector4(1, 0, 0, 1));
            var quad = PreviewQuadMesh.Get(fixture.Vulkan);
            var root = new Node();
            var first = Pane(root, quad, 4f);
            Pane(root, quad, 5f);
            using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size);
            viewer.CollectStatistics = true;

            viewer.Render(root, 0.016);
            Assert.Equal(1, viewer.FrameStats.DrawCalls);

            viewer.MaterialOverride = new MaterialOverride(first, -1, new AssetReference<MaterialAsset>(red.Id));
            viewer.Render(root, 0.016);
            Assert.Equal(2, viewer.FrameStats.DrawCalls);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>A swap to a blended material sorts the draw with the blended ones: the near pane lands over the far one.</summary>
    [Fact]
    public void SwapToABlendedMaterialSortsAsBlended()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-override-blend-");
        try
        {
            var database = new AssetDatabase();
            var red = Register(database, directory, AlphaMode.Blend, new Vector4(1, 0, 0, 1));
            var green = Register(database, directory, AlphaMode.Blend, new Vector4(0, 1, 0, 1));
            var root = new Node();
            var quad = PreviewQuadMesh.Get(fixture.Vulkan);
            var near = Pane(root, quad, 3f);
            Pane(root, quad, 3.5f, green.Id);

            var stacked = Center(root, database,
                new MaterialOverride(near, -1, new AssetReference<MaterialAsset>(red.Id)));

            Assert.True(stacked.R > stacked.G + 8, $"near red should land on top: R={stacked.R}, G={stacked.G}");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
