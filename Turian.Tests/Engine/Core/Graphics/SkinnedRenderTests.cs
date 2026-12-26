namespace Turian.Tests;

/// <summary>Offscreen renders of the skinned strip. Skipped without a Vulkan device.</summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class SkinnedRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 64;

    /// <summary>
    /// The rest pose matches the static strip, and a moved joint matches the static strip moved the same way.
    /// </summary>
    [Fact]
    public void PosedVerticesMatchTheStaticModel()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        using var viewer = Viewer(rig);
        var root = new Node();
        var component = rig.AddStrip(root, strip, new Vector3(0f, 0f, 4f), 3f);
        var reference = new Node();
        var still = new Node { Position = new Vector3(0f, 0f, 4f), Scale = new Vector3(3f), Parent = reference };
        still.AddComponent(new ModelComponent { ModelOverride = strip });

        var rest = Frame(viewer, root);
        Assert.Equal(Frame(viewer, reference), rest);
        Assert.True(Differing(rest, Frame(viewer, new Node())) > size, "the strip was not drawn");

        SkinnedModelRig.Joint(component, 0).Position = new Vector3(0f, 0.25f, 0f);
        still.Position += new Vector3(0f, 0.75f, 0f);
        var moved = Frame(viewer, root);

        Assert.True(Differing(rest, moved) > size, "moving the joint did not move the pixels");
        Assert.True(Differing(Frame(viewer, reference), moved) < 4, "the posed strip is not where the node puts it");
    }

    /// <summary>Without a skin to pose it, a skinned component draws its model as it is.</summary>
    [Fact]
    public void WithoutASkinTheModelStaysStatic()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        using var viewer = Viewer(rig);
        var root = new Node();
        var component = rig.AddStrip(root, strip, new Vector3(0f, 0f, 4f), 3f);
        component.Skin = null;
        var rest = Frame(viewer, root);

        SkinnedModelRig.Joint(component, 1).Rotation = new Vector3(0f, 0f, 90f);

        Assert.Equal(0, Differing(rest, Frame(viewer, root)));
    }

    /// <summary>Components sharing one model keep their own poses.</summary>
    [Fact]
    public void ComponentsSharingAModelPoseIndependently()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        using var viewer = Viewer(rig);
        var root = new Node();
        var first = rig.AddStrip(root, strip, new Vector3(-1f, 0f, 4f), 1.5f);
        var second = rig.AddStrip(root, strip, new Vector3(1f, 0f, 4f), 1.5f);
        var rest = Frame(viewer, root);

        SkinnedModelRig.Joint(first, 1).Rotation = new Vector3(0f, 0f, 90f);
        var one = Frame(viewer, root);
        SkinnedModelRig.Joint(second, 1).Rotation = new Vector3(0f, 0f, 90f);
        var both = Frame(viewer, root);

        Assert.True(Differing(rest, one) > 8, "the first pose did not show");
        Assert.True(Differing(one, both) > 8, "the second component did not pose on its own");
        Assert.Equal(new RenderCullingStats(2, 0), viewer.CullingStats);
    }

    /// <summary>A mesh posed into view is drawn although its bind pose is outside the frustum.</summary>
    [Fact]
    public void CullingUsesThePosedBounds()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        using var viewer = Viewer(rig);
        var root = new Node();
        var component = rig.AddStrip(root, strip, new Vector3(100f, 0f, 4f), 3f);
        Frame(viewer, root);
        Assert.Equal(new RenderCullingStats(0, 1), viewer.CullingStats);

        SkinnedModelRig.Joint(component, 0).Position = new Vector3(-100f / 3f, 0f, 0f);
        var pixels = Frame(viewer, root);

        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
        Assert.True(Differing(pixels, Frame(viewer, new Node())) > size, "the posed strip was not drawn");
    }

    /// <summary>A surface program with its own vertex stage draws the posed vertices.</summary>
    [Fact]
    public void SurfaceProgramDeformsWithTheSkin()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        var directory = Directory.CreateTempSubdirectory("turian-skin-surface-");
        try
        {
            var material = SurfaceProgramRenderTests.RegisterMaterial(rig.Database, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                SurfaceProgram = new SurfaceProgram(
                    SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindFragment),
                    SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindVertex)),
            });
            var root = new Node();
            var component = rig.AddStrip(root, strip, new Vector3(0f, 0f, 4f), 3f);
            component.Materials = [new AssetReference<MaterialAsset>(material.Id)];

            var rest = Once(rig, root);
            SkinnedModelRig.Joint(component, 1).Rotation = new Vector3(0f, 0f, 90f);

            Assert.True(Differing(rest, Once(rig, root)) > 8, "the surface pipeline drew the bind pose");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Steady skinned frames allocate what steady static frames do.</summary>
    [Fact]
    public void SteadyFramesDoNotAllocate()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        var skinned = new Node();
        rig.AddStrip(skinned, strip, new Vector3(0f, 0f, 4f));
        var reference = new Node();
        var still = new Node { Position = new Vector3(0f, 0f, 4f), Parent = reference };
        still.AddComponent(new ModelComponent { ModelOverride = strip });

        var baseline = Allocated(rig, reference);
        var allocated = Allocated(rig, skinned);

        Assert.True(allocated <= baseline + 1024, $"Skinned frames allocated {allocated}, static {baseline}.");
    }

    long Allocated(SkinnedModelRig rig, Node root)
    {
        using var viewer = Viewer(rig);
        for (var i = 0; i < 16; i++)
        {
            viewer.Render(root, 0.016);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 32; i++)
        {
            viewer.Render(root, 0.016);
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    SceneViewerService Viewer(SkinnedModelRig rig) => new(fixture.Vulkan, rig.Database, size, size);

    // A fresh viewer, so a material that reads the renderer's time sees the same time.
    byte[] Once(SkinnedModelRig rig, Node root)
    {
        using var viewer = Viewer(rig);
        return Frame(viewer, root);
    }

    static byte[] Frame(SceneViewerService viewer, Node root)
    {
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    static int Differing(byte[] a, byte[] b)
    {
        var count = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            if (!a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4)))
            {
                count++;
            }
        }

        return count;
    }
}
