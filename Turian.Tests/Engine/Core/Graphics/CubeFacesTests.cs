namespace Turian.Tests;

/// <summary>
/// Captures coloured panes around the origin into a cube through <see cref="StandardRenderSystem.RecordView"/> and
/// samples it back by direction, which pins the orientation of <see cref="CubeFaces"/>. Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class CubeFacesTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const uint faceSize = 64;

    // result[index] = the cube sampled along direction, both given as push constants. From GLSL-like Slang:
    //   result[push.index] = cube.SampleLevel(nearest, float4(push.direction.xyz, 0), 0);
    const string sampleProgram = "AwIjBwAFAQAAACgAKgAAAAAAAAARAAIAAQAAAAoACwBTUFZfS0hSX3N0b3JhZ2VfYnVmZmVyX3N0b3JhZ2VfY2xhc3MAAAAADgADAAAAAAABAAAADwAJAAUAAAACAAAAbWFpbgAAAAAKAAAAFgAAACEAAAAlAAAAEAAGAAIAAAARAAAAAQAAAAEAAAABAAAAAwADAAsAAAABAAAABQAFAAUAAABQdXNoX3N0ZDQzMAAGAAYABQAAAAAAAABkaXJlY3Rpb24AAAAGAAUABQAAAAEAAABpbmRleAAAAAUABAAKAAAAcHVzaAAAAAAFAAcAEwAAAFJXU3RydWN0dXJlZEJ1ZmZlcgAABgAGABMAAAAAAAAAX19tZW1iZXIwAAAABQAEABYAAAByZXN1bHQAAAUABAAhAAAAY3ViZQAAAAAFAAQAJQAAAG5lYXJlc3QABQAGACgAAABzYW1wbGVkSW1hZ2UAAAAABQAEACkAAABzYW1wbGVkAAUABAACAAAAY3NNYWluAABHAAMABQAAAAIAAABIAAUABQAAAAAAAAAjAAAAAAAAAEgABQAFAAAAAQAAACMAAAAQAAAARwAEABEAAAAGAAAAEAAAAEcABAAUAAAABgAAABAAAABHAAMAEwAAAAIAAABIAAUAEwAAAAAAAAAjAAAAAAAAAEcABAAWAAAAIQAAAAIAAABHAAQAFgAAACIAAAAAAAAARwAEACEAAAAhAAAAAAAAAEcABAAhAAAAIgAAAAAAAABHAAQAJQAAACEAAAABAAAARwAEACUAAAAiAAAAAAAAABMAAgABAAAAIQADAAMAAAABAAAAFgADAAYAAAAgAAAAFwAEAAcAAAAGAAAABAAAABUABAAIAAAAIAAAAAAAAAAeAAQABQAAAAcAAAAIAAAAIAAEAAkAAAAJAAAABQAAABUABAALAAAAIAAAAAEAAAArAAQACwAAAAwAAAABAAAAIAAEAA0AAAAJAAAACAAAACsABAALAAAAEAAAAAAAAAAgAAQAEQAAAAwAAAAHAAAAHQADABQAAAAHAAAAHgADABMAAAAUAAAAIAAEABUAAAAMAAAAEwAAACAABAAXAAAACQAAAAcAAAAXAAQAGgAAAAYAAAADAAAAKwAEAAYAAAAdAAAAAAAAABkACQAeAAAABgAAAAMAAAACAAAAAQAAAAAAAAABAAAAAAAAACAABAAgAAAAAAAAAB4AAAAaAAIAIgAAACAABAAkAAAAAAAAACIAAAAbAAMAJwAAAB4AAAA7AAQACQAAAAoAAAAJAAAAOwAEABUAAAAWAAAADAAAADsABAAgAAAAIQAAAAAAAAA7AAQAJAAAACUAAAAAAAAANgAFAAEAAAACAAAAAAAAAAMAAAD4AAIABAAAAEEABQANAAAADgAAAAoAAAAMAAAAPQAEAAgAAAAPAAAADgAAAEEABgARAAAAEgAAABYAAAAQAAAADwAAAEEABQAXAAAAGAAAAAoAAAAQAAAAPQAEAAcAAAAZAAAAGAAAAE8ACAAaAAAAGwAAABkAAAAZAAAAAAAAAAEAAAACAAAAUAAFAAcAAAAcAAAAGwAAAB0AAAA9AAQAHgAAAB8AAAAhAAAAPQAEACIAAAAjAAAAJQAAAFYABQAnAAAAKAAAAB8AAAAjAAAAWAAHAAcAAAApAAAAKAAAABwAAAACAAAAHQAAAD4AAwASAAAAKQAAAP0AAQA4AAEA";

    static readonly Color[] Tints = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(1, 1, 0), new(1, 0, 1), new(0, 1, 1)];

    // Each pane sits off the face's centre along both texture axes, so a flip or a swap moves it.
    static (Vector3 Position, Vector3 Mirrored) Pane(int face)
    {
        var (a, b) = (face / 2) switch
        {
            0 => (Vector3.UnitZ, Vector3.UnitY),
            1 => (Vector3.UnitX, Vector3.UnitZ),
            _ => (Vector3.UnitX, Vector3.UnitY),
        };
        var centre = CubeFaces.Forward(face) * 4f;
        return (centre + (a * 2f) + (b * 1.2f), centre - (a * 2f) - (b * 1.2f));
    }

    static Node PaneScene(Model quad)
    {
        var root = new Node();
        for (var face = 0; face < CubeFaces.Count; face++)
        {
            // The quad's normal is -Z, so +Z turns to the face's direction.
            var orientation = face switch
            {
                0 => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
                1 => Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2),
                2 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2),
                3 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
                4 => Quaternion.Identity,
                _ => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI),
            };
            var node = new Node { Position = Pane(face).Position, Scale = new Vector3(1.2f), Parent = root };
            node.Orientation = orientation;
            node.AddComponent(new ModelComponent { ModelOverride = quad, Color = Tints[face] });
            root.Children.Add(node);
        }

        var light = new Node { Parent = root };
        light.AddComponent(LightComponent.CreatePointLight(100f, Vector4.One));
        root.Children.Add(light);
        return root;
    }

    /// <summary>Sampling along a pane's direction returns its colour, and the mirrored direction stays empty.</summary>
    [Fact]
    public void SamplingByDirectionReturnsWhatTheFaceSaw()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var vulkan = fixture.Vulkan;
        var vk = vulkan.Vk;
        using var globalLayout = new DescriptorSetLayoutBuilder(vk, vulkan.Device)
            .AddBinding(0, DescriptorType.UniformBuffer, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit)
            .Build();
        using var lighting = new LightingSet(vulkan, 1);
        using var standard = new StandardRenderSystem(vulkan, new AssetDatabase(),
            globalLayout.GetDescriptorSetLayout(), lighting.Layout.GetDescriptorSetLayout());
        using var views = new ViewUniforms(vulkan, globalLayout, 1);
        var extent = new Extent2D(faceSize, faceSize);
        using var cube = new GpuImage(vulkan, extent, HdrTarget.Format,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit, ImageViewType.TypeCubeArray, 6);
        using var depth = new GpuImage(vulkan, extent, vulkan.Device.FindDepthFormat(),
            ImageUsageFlags.DepthStencilAttachmentBit);
        var ubo = new GlobalUbo();
        var info = new FrameInfo
        {
            Camera = new EditorCamera(),
            Root = PaneScene(PreviewQuadMesh.Get(vulkan)),
        };
        standard.Prepare(info, ubo);
        lighting.Upload(0, LightingUbo.Disabled());
        views.Begin(0);

        using var sampler = new Sample(vulkan, cube.View);
        vulkan.Device.RunOnce(commandBuffer =>
        {
            info.CommandBuffer = commandBuffer;
            standard.UploadBatches(info);
            cube.Transition(commandBuffer, ImageLayout.ColorAttachmentOptimal,
                PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
            for (var face = 0; face < CubeFaces.Count; face++)
            {
                depth.Transition(commandBuffer, ImageLayout.DepthStencilAttachmentOptimal,
                    PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
                    AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.DepthStencilAttachmentWriteBit);
                var view = new SceneView(CubeFaces.View(Vector3.Zero, face), CubeFaces.Projection(0.1f, 50f),
                    Vector3.Zero, CubeFaces.Forward(face), new Rect2D(default, extent));
                var set = views.Add(view, ubo);
                DynamicRendering.Begin(vk, commandBuffer, extent, cube.LayerView((uint)face), depth.View);
                standard.RecordView(commandBuffer, 0, view, ScenePass.Capture, set, lighting.Capture(0));
                vk.CmdEndRendering(commandBuffer);
            }

            cube.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal, PipelineStageFlags2.ComputeShaderBit,
                AccessFlags2.ShaderSampledReadBit);
            for (var face = 0; face < CubeFaces.Count; face++)
            {
                var (position, mirrored) = Pane(face);
                sampler.Record(commandBuffer, Vector3.Normalize(position), face * 2);
                sampler.Record(commandBuffer, Vector3.Normalize(mirrored), (face * 2) + 1);
            }

            sampler.MakeHostVisible(commandBuffer);
        });

        Assert.Equal(CubeFaces.Count, standard.CasterCount);
        var results = sampler.Results;
        for (var face = 0; face < CubeFaces.Count; face++)
        {
            var seen = results[face * 2];
            var tint = Tints[face];
            var on = (tint.R * seen.X) + (tint.G * seen.Y) + (tint.B * seen.Z);
            var off = ((1 - tint.R) * seen.X) + ((1 - tint.G) * seen.Y) + ((1 - tint.B) * seen.Z);
            Assert.True(on > 0.2f && off < on * 0.25f && seen.W > 0.99f, $"face {face} saw {seen}");
            Assert.True(results[(face * 2) + 1].W < 0.01f, $"face {face} mirrored saw {results[(face * 2) + 1]}");
        }
    }

    /// <summary>The compute dispatch that reads the cube back along one direction at a time.</summary>
    sealed unsafe class Sample : IDisposable
    {
        readonly Vulkan vulkan;
        readonly Engine.Core.DescriptorSetLayout layout;
        readonly Engine.Core.DescriptorPool pool;
        readonly ComputePipeline pipeline;
        readonly Engine.Core.Buffer results;
        readonly Sampler sampler;
        readonly DescriptorSet set;

        public Sample(Vulkan vulkan, ImageView cube)
        {
            this.vulkan = vulkan;
            var vk = vulkan.Vk;
            layout = new DescriptorSetLayoutBuilder(vk, vulkan.Device)
                .AddBinding(0, DescriptorType.SampledImage, ShaderStageFlags.ComputeBit)
                .AddBinding(1, DescriptorType.Sampler, ShaderStageFlags.ComputeBit)
                .AddBinding(2, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit)
                .Build();
            pool = new DescriptorPoolBuilder(vk, vulkan.Device).SetMaxSets(1)
                .AddPoolSize(DescriptorType.SampledImage, 1)
                .AddPoolSize(DescriptorType.Sampler, 1)
                .AddPoolSize(DescriptorType.StorageBuffer, 1)
                .Build();
            results = new Engine.Core.Buffer(vulkan, 16, 12, BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _ = results.Map();
            var samplerInfo = new SamplerCreateInfo { SType = StructureType.SamplerCreateInfo };
            _ = vk.CreateSampler(vulkan.Device.VkDevice, in samplerInfo, null, out sampler);
            _ = new DescriptorSetWriter(vk, vulkan.Device, layout)
                .WriteImage(0, new DescriptorImageInfo
                {
                    ImageView = cube,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
                })
                .WriteImage(1, new DescriptorImageInfo { Sampler = sampler })
                .WriteBuffer(2, results.DescriptorInfo())
                .Build(pool, layout.GetDescriptorSetLayout(), ref set);
            pipeline = new ComputePipeline(vulkan, Convert.FromBase64String(sampleProgram),
                [layout.GetDescriptorSetLayout()], 32);
        }

        public Span<Vector4> Results => results.AsSpan<Vector4>();

        public void Record(CommandBuffer commandBuffer, Vector3 direction, int index)
        {
            pipeline.Bind(commandBuffer);
            pipeline.BindSet(commandBuffer, set);
            pipeline.Push(commandBuffer, new PushData(new Vector4(direction, 0f), (uint)index));
            vulkan.Vk.CmdDispatch(commandBuffer, 1, 1, 1);
        }

        public void MakeHostVisible(CommandBuffer commandBuffer)
        {
            var barrier = new MemoryBarrier2
            {
                SType = StructureType.MemoryBarrier2,
                SrcStageMask = PipelineStageFlags2.ComputeShaderBit,
                SrcAccessMask = AccessFlags2.ShaderStorageWriteBit,
                DstStageMask = PipelineStageFlags2.HostBit,
                DstAccessMask = AccessFlags2.HostReadBit,
            };
            var dependency = new DependencyInfo
            {
                SType = StructureType.DependencyInfo,
                MemoryBarrierCount = 1,
                PMemoryBarriers = &barrier,
            };
            vulkan.Vk.CmdPipelineBarrier2(commandBuffer, &dependency);
        }

        public void Dispose()
        {
            pipeline.Dispose();
            pool.Dispose();
            layout.Dispose();
            results.Dispose();
            vulkan.Vk.DestroySampler(vulkan.Device.VkDevice, sampler, null);
        }

        readonly record struct PushData(Vector4 Direction, uint Index, uint A = 0, uint B = 0, uint C = 0);
    }
}
