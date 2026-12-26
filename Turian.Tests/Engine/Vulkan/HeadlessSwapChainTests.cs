using Silk.NET.Vulkan.Extensions.EXT;

namespace Turian.Tests;

/// <summary>Runs the swap-chain renderer without a window, over <c>VK_EXT_headless_surface</c>.</summary>
[Collection(SerialTests.Name)]
public sealed unsafe class HeadlessSwapChainTests
{
    sealed class HeadlessSurfaceHost : ISurfaceHost
    {
        public IReadOnlyList<string> RequiredInstanceExtensions { get; } =
            ["VK_KHR_surface", "VK_EXT_headless_surface"];

        public Int2 FramebufferSize => new(64, 48);

        public event Action<Int2>? Resized { add { } remove { } }

        public event Action? SurfaceLost { add { } remove { } }

        public event Action? SurfaceRestored { add { } remove { } }

        public event Action? Closing { add { } remove { } }

        public SurfaceKHR CreateSurface(Vk vk, Instance instance)
        {
            Assert.True(vk.TryGetInstanceExtension(instance, out ExtHeadlessSurface extension));
            var info = new HeadlessSurfaceCreateInfoEXT { SType = StructureType.HeadlessSurfaceCreateInfoExt };
            Assert.Equal(Result.Success, extension.CreateHeadlessSurface(instance, in info, null, out var surface));
            return surface;
        }

        public void DestroySurface(Vk vk, Instance instance, SurfaceKHR surface)
        {
            Assert.True(vk.TryGetInstanceExtension(instance, out Silk.NET.Vulkan.Extensions.KHR.KhrSurface extension));
            extension.DestroySurface(instance, surface, null);
        }

        public void Run(Action<double> frame) => throw new NotSupportedException();

        public void Close()
        {
        }

        public Silk.NET.Input.IInputContext CreateInput() => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    /// <summary>The renderer manager builds its passes, records frames against the swap chain and tears down.</summary>
    [Fact]
    public void RendererManagerRecordsFramesOnAHeadlessSurface()
    {
        using var host = new HeadlessSurfaceHost();
        Vulkan vulkan;
        try
        {
            vulkan = new Vulkan(host, NullLogger.Instance);
        }
        catch (Exception error)
        {
            Assert.Skip($"no headless Vulkan surface: {error.Message}");
            return;
        }

        try
        {
            using var manager = new RendererManager(host, vulkan, new AssetDatabase(), NullLogger.Instance);
            manager.Initialize();
            var root = new Node();
            SurfaceProgramRenderTests.AddPane(root, PreviewQuadMesh.Get(vulkan), Guid.Empty, 4f);
            var camera = new EditorCamera();
            camera.Resize(64, 48);

            // More frames than are in flight, so every slot is reused.
            for (var i = 0; i < 5; i++)
            {
                manager.Render(0.016, camera, root);
            }

            Assert.Equal(1, manager.CullingStats.Submitted);
        }
        finally
        {
            vulkan.Device.Dispose();
        }
    }
}
