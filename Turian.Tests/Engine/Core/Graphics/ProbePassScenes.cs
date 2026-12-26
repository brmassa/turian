using System.Runtime.InteropServices;

namespace Turian.Tests;

/// <summary>Scenes, materials and a headless renderer for the probe pass tests.</summary>
sealed class ProbeScene : IDisposable
{
    public const int Size = 128;

    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("turian-probes-");
    readonly Vulkan vulkan;
    readonly VulkanModel box;
    readonly List<Guid> textures = [];

    public AssetDatabase Database { get; } = new();
    public Node Root { get; } = new();
    public SceneViewerService Viewer { get; }
    public byte[] Pixels { get; } = new byte[Size * Size * 4];

    public ProbeScene(Vulkan vulkan)
    {
        this.vulkan = vulkan;
        box = Box(vulkan);
        Viewer = new SceneViewerService(vulkan, Database, Size, Size) { ClearColor = new Vector4(0, 0, 0, 0) };
    }

    /// <summary>Puts the camera at <paramref name="eye"/> looking at <paramref name="target"/>.</summary>
    public void Look(Vector3 eye, Vector3 target)
    {
        Viewer.Camera.Position = eye;
        Viewer.Camera.LookIn(target - eye, Vector3.UnitY);
    }

    public T Add<T>(T component, Vector3 position = default) where T : Component
    {
        var node = new Node { Position = position, Parent = Root };
        node.AddComponent(component);
        Root.Children.Add(node);
        return component;
    }

    /// <summary>A black material that emits <paramref name="color"/>.</summary>
    public Guid Glowing(Vector3 color) => SurfaceProgramRenderTests.RegisterMaterial(Database, directory,
        new MaterialAsset
        {
            Id = Guid.NewGuid(),
            BaseColorFactor = new Vector4(0, 0, 0, 1),
            EmissiveFactor = color,
        }).Id;

    public Guid Material(Vector4 color, float metallic = 0f, float roughness = 1f) =>
        SurfaceProgramRenderTests.RegisterMaterial(Database, directory, new MaterialAsset
        {
            Id = Guid.NewGuid(),
            BaseColorFactor = color,
            MetallicFactor = metallic,
            RoughnessFactor = roughness,
        }).Id;

    public void AddBox(Vector3 center, Vector3 size, Guid material) => AddModel(box, center, size, material);

    public void AddSphere(Vector3 center, float diameter, Guid material) =>
        AddModel(PreviewSphereMesh.Get(vulkan), center, new Vector3(diameter), material);

    /// <summary>An equirectangular half-float texture coloured by the world direction of each texel.</summary>
    public AssetReference<TextureAsset> Panorama(Func<Vector3, Vector3> color)
    {
        const int width = 128;
        const int height = 64;
        var texels = new byte[width * height * 8];
        for (var y = 0; y < height; y++)
        {
            var polar = MathF.PI * (y + 0.5f) / height;
            for (var x = 0; x < width; x++)
            {
                var azimuth = ((x + 0.5f) / width - 0.5f) * 2f * MathF.PI;
                var value = color(new Vector3(MathF.Sin(polar) * MathF.Sin(azimuth), MathF.Cos(polar),
                    -MathF.Sin(polar) * MathF.Cos(azimuth)));
                float[] channels = [value.X, value.Y, value.Z, 1f];
                for (var c = 0; c < 4; c++)
                {
                    _ = BitConverter.TryWriteBytes(texels.AsSpan((y * width + x) * 8 + c * 2), (Half)channels[c]);
                }
            }
        }

        var path = Path.Combine(directory.CreateSubdirectory("Assets").FullName, $"{Guid.NewGuid():N}.ktx2");
        HdrKtx2Writer.Save(path, new Ktx2Texture
        {
            Format = TextureFormats.Rgba16Float,
            Width = width,
            Height = height,
            Levels = [texels],
        });
        var texture = new TextureAsset { Id = Guid.NewGuid(), RelativePath = path };
        Assert.True(Database.RegisterAsset(texture, path));
        textures.Add(texture.Id);
        return new AssetReference<TextureAsset>(texture.Id);
    }

    public byte[] Render(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
        {
            Viewer.Render(Root, 0.016);
        }

        Viewer.CopyPixels(Pixels);
        return Pixels;
    }

    /// <summary>The average red, green, blue and alpha of the 5 x 5 pixels around a point.</summary>
    public (int R, int G, int B, int A) At(int x, int y)
    {
        int r = 0, g = 0, b = 0, a = 0;
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var at = ((y + dy) * Size + x + dx) * 4;
                (b, g, r, a) = (b + Pixels[at], g + Pixels[at + 1], r + Pixels[at + 2], a + Pixels[at + 3]);
            }
        }

        return (r / 25, g / 25, b / 25, a / 25);
    }

    /// <summary>Writes the last frame as a PNG into the folder TURIAN_SHOTS names, for looking at.</summary>
    public void Shot(string name)
    {
        if (Environment.GetEnvironmentVariable("TURIAN_SHOTS") is not { } folder)
        {
            return;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(Pixels, 0, bitmap.GetPixels(), Pixels.Length);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), data.ToArray());
    }

    public void Dispose()
    {
        foreach (var id in textures)
        {
            TextureAsset.InvalidateCacheEntry(id);
        }

        Viewer.Dispose();
        box.Dispose();
        directory.Delete(recursive: true);
    }

    void AddModel(Model model, Vector3 center, Vector3 size, Guid material)
    {
        var node = new Node { Position = center, Scale = size, Parent = Root };
        node.AddComponent(new ModelComponent
        {
            ModelOverride = model,
            Materials = [new AssetReference<MaterialAsset>(material)],
        });
        Root.Children.Add(node);
    }

    // A unit cube with a normal per face; culling is off, so winding does not matter.
    static VulkanModel Box(Vulkan vulkan)
    {
        var vertices = new Vertex[24];
        var indices = new uint[36];
        for (var face = 0; face < 6; face++)
        {
            var normal = CubeFaces.Forward(face);
            var u = MathF.Abs(normal.Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY;
            var v = Vector3.Cross(normal, u);
            for (var corner = 0; corner < 4; corner++)
            {
                var position = (normal + u * (corner is 1 or 2 ? 1 : -1) + v * (corner >= 2 ? 1 : -1)) * 0.5f;
                vertices[face * 4 + corner] = new Vertex(position, Vector3.One) { Normal = normal };
            }

            var first = (uint)face * 4;
            new[] { first, first + 1, first + 2, first, first + 2, first + 3 }.CopyTo(indices, face * 6);
        }

        return new VulkanModel(vulkan, new ModelBuilder { Vertices = vertices, Indices = indices });
    }
}
