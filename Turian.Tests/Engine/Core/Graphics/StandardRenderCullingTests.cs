using static Turian.Tests.StandardRenderSystemTests;

namespace Turian.Tests;

/// <summary>
/// Checks which draws <see cref="StandardRenderSystem"/> culls against the camera, and the world bounds it culls with.
/// Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class StandardRenderCullingTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    readonly VulkanFixture fixture = fixture.WithoutSpreadingLight();

    const int size = 32;

    /// <summary>Offscreen draws are removed without changing pixels, and moving a parent refreshes cached bounds.</summary>
    [Fact]
    public void FrustumCullingPreservesPixelsAndTracksParentChanges()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var quad = PreviewQuadMesh.Get(fixture.Vulkan);
        var root = QuadScene(quad, withLight: true);
        var parent = new Node { Position = new Vector3(1000f, 0f, 0f), Parent = root };
        root.Children.Add(parent);
        var child = new Node { Position = new Vector3(0f, 0f, 4f), Parent = parent };
        child.AddComponent(new ModelComponent { ModelOverride = quad });
        parent.Children.Add(child);

        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        var unculled = new byte[size * size * 4];
        var culled = new byte[size * size * 4];
        viewer.UseFrustumCulling = false;
        viewer.Render(root, 0.016);
        viewer.CopyPixels(unculled);
        Assert.Equal(new RenderCullingStats(2, 0), viewer.CullingStats);

        viewer.UseFrustumCulling = true;
        viewer.Render(root, 0.016);
        viewer.CopyPixels(culled);
        Assert.Equal(new RenderCullingStats(1, 1), viewer.CullingStats);
        Assert.Equal(unculled, culled);

        parent.Position = Vector3.Zero;
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(2, 0), viewer.CullingStats);
        viewer.Camera.LookIn(-Vector3.UnitZ, Vector3.UnitY);
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(0, 2), viewer.CullingStats);
    }

    /// <summary>Separate submeshes cull independently, and replacing a model rebuilds its cached bounds.</summary>
    [Fact]
    public void FrustumCullingTracksSubmeshesAndModelReplacement()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var model = new VulkanModel(fixture.Vulkan, new ModelBuilder
        {
            Vertices = [new(new(-1f, -1f, 0f), Vector3.One), new(new(1f, -1f, 0f), Vector3.One),
                new(new(0f, 1f, 0f), Vector3.One), new(new(999f, -1f, 0f), Vector3.One),
                new(new(1001f, -1f, 0f), Vector3.One), new(new(1000f, 1f, 0f), Vector3.One)],
            Indices = [0, 1, 2, 3, 4, 5],
            SubMeshes = [new SubMesh(0, 3), new SubMesh(3, 3)],
        });
        Assert.Equal(new Bounds(new Vector3(-1f, -1f, 0f), new Vector3(1001f, 1f, 0f)), model.Bounds);
        var root = QuadScene(model, withLight: false);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 1), viewer.CullingStats);
        root.Children[0].GetComponent<ModelComponent>()!.ModelOverride = PreviewQuadMesh.Get(fixture.Vulkan);
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
    }

    /// <summary>Gathered bounds follow live components through reordering, filtering, replacement and scene switches.</summary>
    [Fact]
    public void PreparedBoundsFollowChangingSceneMembership()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var quad = PreviewQuadMesh.Get(fixture.Vulkan);
        var root = QuadScene(quad, withLight: false);
        var visible = root.Children[0];
        var hidden = new Node { Position = new Vector3(1000f, 0f, 4f), Parent = root };
        hidden.AddComponent(new ModelComponent { ModelOverride = quad });
        root.Children.Add(hidden);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        var expected = new byte[size * size * 4];
        var actual = new byte[expected.Length];
        viewer.Render(root, 0.016);
        viewer.CopyPixels(expected);
        Assert.Equal(new RenderCullingStats(1, 1), viewer.CullingStats);

        root.Children.Move(0, 1);
        viewer.Render(root, 0.016);
        viewer.CopyPixels(actual);
        Assert.Equal(expected, actual);
        Assert.Equal(new RenderCullingStats(1, 1), viewer.CullingStats);
        visible.IsActive = false;
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(0, 1), viewer.CullingStats);
        visible.IsActive = true;
        hidden.GetComponent<ModelComponent>()!.ModelOverride = null;
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
        hidden.GetComponent<ModelComponent>()!.ModelOverride = quad;
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 1), viewer.CullingStats);
        viewer.Render(new Node(), 0.016);
        Assert.Equal(new RenderCullingStats(0, 0), viewer.CullingStats);
        viewer.Render(root, 0.016);
        viewer.CopyPixels(actual);
        Assert.Equal(expected, actual);
        Assert.Equal(new RenderCullingStats(1, 1), viewer.CullingStats);
    }

    /// <summary>A resized viewer retains its culling setting and treats negative scale conservatively.</summary>
    [Fact]
    public void ResizePreservesCullingSetting()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var root = QuadScene(PreviewQuadMesh.Get(fixture.Vulkan), withLight: false);
        root.Children[0].Scale = new Vector3(-8f, 3f, 2f);
        root.Children[0].Rotation = new Vector3(0f, 40f, 20f);
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
        viewer.UseFrustumCulling = false;
        viewer.Resize(size * 2, size);
        Assert.False(viewer.UseFrustumCulling);
        viewer.Camera.Position = new Vector3(1000f);
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
        viewer.UseFrustumCulling = true;
        viewer.Render(root, 0.016);
        Assert.Equal(new RenderCullingStats(0, 1), viewer.CullingStats);
    }

    /// <summary>A range cache holds only selected submeshes, reuses storage and refreshes on range or transform edits.</summary>
    [Fact]
    public void WorldBoundsCacheTracksSelectedRange()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var model = new VulkanModel(fixture.Vulkan, new ModelBuilder
        {
            Vertices = [new(new Vector3(-1f), Vector3.One), new(new Vector3(2f), Vector3.One)],
            Indices = [0, 1],
            SubMeshes = [new SubMesh(0, 1), new SubMesh(1, 1)],
        });
        var cached = new WorldBoundsCache();
        var transform = new Transform { Position = new Vector3(10f) };
        cached.Update(model, transform, 0, 1, 1);
        var storage = cached.Bounds;
        Assert.Equal(new Bounds(new Vector3(9f), new Vector3(9f)), Assert.Single(storage));
        Assert.Equal(transform.Matrix4X4(), cached.ModelMatrix);
        Assert.Equal(transform.NormalMatrix(), cached.NormalMatrix);
        cached.Update(model, transform, 0, 1, 1);
        Assert.Same(storage, cached.Bounds);

        cached.Update(model, transform, 1, 1, 1);
        Assert.Same(storage, cached.Bounds);
        Assert.Equal(new Bounds(new Vector3(12f), new Vector3(12f)), Assert.Single(storage));
        cached.Update(model, Transform.Identity, 1, 1, 1);
        Assert.Equal(new Bounds(new Vector3(2f), new Vector3(2f)), Assert.Single(storage));
        cached.Update(model, Transform.Identity, 0, 2, 1);
        Assert.Equal(2, cached.Bounds.Length);
        Assert.Equal(new Bounds(new Vector3(-1f), new Vector3(-1f)), cached.Bounds[0]);
        cached.Update(model, Transform.Identity, 0, 0, 1);
        Assert.Empty(cached.Bounds);
    }

    /// <summary>A mesh asset's selected submesh range controls culling independently of the rest of its model.</summary>
    [Fact]
    public void MeshReferenceCullsOnlyItsSelectedRange()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var model = new VulkanModel(fixture.Vulkan, new ModelBuilder
        {
            Vertices = [new(new(-1f, -1f, 0f), Vector3.One), new(new(1f, -1f, 0f), Vector3.One),
                new(new(0f, 1f, 0f), Vector3.One), new(new(999f, -1f, 0f), Vector3.One),
                new(new(1001f, -1f, 0f), Vector3.One), new(new(1000f, 1f, 0f), Vector3.One)],
            Indices = [0, 1, 2, 3, 4, 5],
            SubMeshes = [new SubMesh(0, 3), new SubMesh(3, 3)],
        });
        var directory = Directory.CreateTempSubdirectory("turian-culling-range-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "Assets"));
            var mesh = new MeshAsset
            {
                Id = Guid.NewGuid(),
                RelativePath = Path.Combine(directory.FullName, "Assets", "mesh.mesh"),
                Model = new AssetReference<ModelAsset>(Guid.NewGuid()),
                SubMeshStart = 1,
                SubMeshCount = 1,
            };
            var payload = Path.Combine(directory.FullName, "mesh.json");
            File.WriteAllText(payload, Serializer.Serialize(mesh));
            var database = new AssetDatabase();
            Assert.True(database.RegisterAsset(mesh, payload));
            using var services = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
            var root = QuadScene(model, withLight: false);
            root.Children[0].GetComponent<ModelComponent>()!.Mesh = new AssetReference<MeshAsset>(mesh.Id);
            root.Awake(null, services);
            using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size);
            viewer.Render(root, 0.016);
            Assert.Equal(new RenderCullingStats(0, 1), viewer.CullingStats);
            viewer.UseFrustumCulling = false;
            viewer.Render(root, 0.016);
            Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
