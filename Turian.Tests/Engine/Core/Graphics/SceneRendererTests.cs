namespace Turian.Tests;

/// <summary>
/// The frame the scene renderer hands to the display pass: the lighting block's layout, the composite over the
/// background and the passes' pipelines. Rendering tests are skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class SceneRendererTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 32;
    const int center = (((size / 2) * size) + (size / 2)) * 4;

    /// <summary>The offsets and size are those slangc reflects for <c>LightingUbo</c> in lighting.slang.</summary>
    [Fact]
    public void LightingBlockMatchesTheShaderLayout()
    {
        var ubo = default(LightingUbo);
        int Offset<T>(ref T field) => (int)Unsafe.ByteOffset(ref Unsafe.As<LightingUbo, byte>(ref ubo),
            ref Unsafe.As<T, byte>(ref field));

        Assert.Equal(
            [0, 64, 128, 192, 512, 592, 608, 768, 784, 800, 816, 832, 848, 1232],
            [
                Offset(ref ubo.ViewProjection), Offset(ref ubo.InverseViewProjection),
                Offset(ref ubo.PreviousViewProjection), Offset(ref ubo.CascadeMatrices), Offset(ref ubo.CascadeInfo),
                Offset(ref ubo.DirectionalShadow), Offset(ref ubo.PointShadows), Offset(ref ubo.CameraPosition),
                Offset(ref ubo.Viewport), Offset(ref ubo.Features), Offset(ref ubo.Environment),
                Offset(ref ubo.ShadowMaps), Offset(ref ubo.Probes), Offset(ref ubo.Volumes),
            ]);
        Assert.Equal(1488, Unsafe.SizeOf<LightingUbo>());
    }

    byte[] Render(Vulkan vulkan, Node root, Vector4 background, AssetDatabase? database = null,
        Texture? overlay = null)
    {
        using var viewer = new SceneViewerService(vulkan, database ?? new AssetDatabase(), size, size);
        viewer.ClearColor = background;
        viewer.OverlayTexture = overlay;
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    static byte[] Pixel(byte[] frame, int at) => frame.AsSpan(at, 4).ToArray();

    /// <summary>Where nothing is drawn, the background reaches the target untouched by exposure or tone mapping.</summary>
    [Fact]
    public void BackgroundPassesThroughExactly()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var pixels = Render(fixture.Vulkan, new Node(), new Vector4(0.2f, 0.6f, 0.05f, 0.6f));

        // BGRA, colour sRGB encoded and alpha linear.
        Assert.Equal([63, 203, 124, 153], Pixel(pixels, 0));
        Assert.Equal([63, 203, 124, 153], Pixel(pixels, center));
    }

    /// <summary>A blended surface covers its alpha's share of the background and of the target's alpha.</summary>
    [Theory]
    [InlineData(1f)]
    [InlineData(0f)]
    public void BlendedSurfaceLeavesItsShareOfTheBackground(float backgroundAlpha)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-scene-blend-");
        try
        {
            var database = new AssetDatabase();
            var material = SurfaceProgramRenderTests.RegisterMaterial(database, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                AlphaMode = AlphaMode.Blend,
                BaseColorFactor = new Vector4(0, 0, 0, 0.6f),
            });
            var root = new Node();
            SurfaceProgramRenderTests.AddPane(root, PreviewQuadMesh.Get(fixture.Vulkan), material.Id, 4f);

            var pixel = Pixel(Render(fixture.Vulkan, root, new Vector4(1, 0, 0, backgroundAlpha), database), center);

            // 0.4 of linear red is left; the unlit pane adds only its coverage.
            Assert.InRange(pixel[2], 169, 171);
            Assert.InRange(pixel[0], 0, 1);
            var alpha = (int)MathF.Round((0.6f + (backgroundAlpha * 0.4f)) * 255f);
            Assert.InRange(pixel[3], alpha - 1, alpha + 1);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>The overlay is drawn after the composite, so its colours ignore the exposure and tone mapper.</summary>
    [Fact]
    public void OverlayColoursAreNotToneMapped()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var rgba = new byte[size * size * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (240, 130, 40, 255);
        }

        using var overlay = new Texture(fixture.Vulkan, size, size, rgba, isSrgb: true);

        var pixel = Pixel(Render(fixture.Vulkan, new Node(), Vector4.One, overlay: overlay), center);

        Assert.Equal([40, 130, 240, 255], pixel);
    }

    /// <summary>Without multisampling the scene renders straight into the HDR image and composites the same way.</summary>
    [Fact]
    public void RendersWithOneSample()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var settings = new AppSettings();
        settings.Loaded.Use(new GraphicsSettings { MsaaSamples = 1 });
        var vulkan = new Vulkan(Log.Logger, settings);
        try
        {
            Assert.Equal(SampleCountFlags.Count1Bit, vulkan.Device.MsaaSamples);
            var root = new Node();
            SurfaceProgramRenderTests.AddPane(root, PreviewQuadMesh.Get(vulkan), Guid.Empty, 4f, scale: 4f);
            var light = new Node { Position = new Vector3(0, 0, 2), Parent = root };
            light.AddComponent(LightComponent.CreatePointLight(20f, Vector4.One));
            root.Children.Add(light);

            var pixels = Render(vulkan, root, new Vector4(1, 0, 0, 1));

            Assert.Equal([0, 0, 255, 255], Pixel(pixels, 0));
            Assert.True(pixels[center + 1] > 100, $"lit pane BGRA={string.Join(",", Pixel(pixels, center))}");
        }
        finally
        {
            vulkan.Device.Dispose();
        }
    }

    /// <summary>
    /// The prepass and shadow passes build and record their pipelines for opaque, masked and instanced geometry, and a
    /// frame that records no view builds no casters.
    /// </summary>
    [Fact]
    public void DepthPassesRecordEveryKindOfCaster()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var vulkan = fixture.Vulkan;
        var vk = vulkan.Vk;
        var directory = Directory.CreateTempSubdirectory("turian-scene-casters-");
        try
        {
            var database = new AssetDatabase();
            var mask = SurfaceProgramRenderTests.RegisterMaterial(database, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                AlphaMode = AlphaMode.Mask,
                AlphaCutoff = 0.5f,
            });
            var quad = PreviewQuadMesh.Get(vulkan);
            var root = new Node();
            SurfaceProgramRenderTests.AddPane(root, quad, Guid.Empty, 4f);
            SurfaceProgramRenderTests.AddPane(root, quad, mask.Id, 5f);

            using var globalLayout = new DescriptorSetLayoutBuilder(vk, vulkan.Device)
                .AddBinding(0, DescriptorType.UniformBuffer, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit)
                .Build();
            using var lighting = new LightingSet(vulkan, 1);
            using var standard = new StandardRenderSystem(vulkan, database, globalLayout.GetDescriptorSetLayout(),
                lighting.Layout.GetDescriptorSetLayout());
            using var views = new ViewUniforms(vulkan, globalLayout, 1);
            var extent = new Extent2D(size, size);
            using var normals = new GpuImage(vulkan, extent, ScenePasses.NormalRoughnessFormat,
                ImageUsageFlags.ColorAttachmentBit, samples: vulkan.Device.MsaaSamples);
            using var depth = new GpuImage(vulkan, extent, ScenePasses.ShadowFormat,
                ImageUsageFlags.DepthStencilAttachmentBit);
            using var sceneDepth = new GpuImage(vulkan, extent, vulkan.Device.FindDepthFormat(),
                ImageUsageFlags.DepthStencilAttachmentBit, samples: vulkan.Device.MsaaSamples);
            var camera = new EditorCamera();
            var ubo = new GlobalUbo();
            var info = new FrameInfo { Camera = camera, Root = root };
            standard.Prepare(info, ubo);
            Assert.Equal(0, standard.CasterCount);
            views.Begin(0);
            var view = new SceneView(camera.GetViewMatrix(), camera.GetProjectionMatrix(), camera.Position,
                camera.Front, new Rect2D(default, extent));
            var set = views.Add(view, ubo);

            vulkan.Device.RunOnce(commandBuffer =>
            {
                normals.Transition(commandBuffer, ImageLayout.ColorAttachmentOptimal,
                    PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
                foreach (var image in new[] { depth, sceneDepth })
                {
                    image.Transition(commandBuffer, ImageLayout.DepthStencilAttachmentOptimal,
                        PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
                        AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.DepthStencilAttachmentWriteBit);
                }

                DynamicRendering.Begin(vk, commandBuffer, extent, default, depth.View);
                standard.RecordView(commandBuffer, 0, view, ScenePass.Shadow, set, default);
                vk.CmdEndRendering(commandBuffer);
                DynamicRendering.Begin(vk, commandBuffer, extent, normals.View, sceneDepth.View);
                standard.RecordView(commandBuffer, 0, view, ScenePass.Prepass, set, default);
                vk.CmdEndRendering(commandBuffer);
            });

            Assert.Equal(2, standard.CasterCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
