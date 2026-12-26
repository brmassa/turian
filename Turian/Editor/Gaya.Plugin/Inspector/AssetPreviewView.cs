namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws a small render of the selected asset above its import settings. Resolves a provider from
/// <see cref="AssetPreviewCatalog"/> and draws nothing for asset types without one.
/// </summary>
sealed partial class AssetPreviewView : IDisposable
{
    const uint initialSize = 256;
    const float previewHeight = 260f;

    readonly Node emptyRoot = new() { Name = "__AssetPreviewEmpty" };
    readonly Vulkan vulkan;
    readonly AssetDatabase assets;
    readonly AssetPreviewCatalog catalog;
    readonly StudioLocalization text;

    // Set from the importer's thread; read on the next frame.
    volatile bool reimported;
    Node root;

    SceneViewerService? service;
    byte[] pixels = [];
    SKImage? frame;

    AssetPreviewScene? scene;
    Guid sceneAssetId;
    Type? sceneProviderType;

    public AssetPreviewView(Vulkan vulkan, AssetDatabase assets, AssetPreviewCatalog catalog,
        StudioLocalization? localization = null)
    {
        this.vulkan = vulkan;
        this.assets = assets;
        this.catalog = catalog;
        text = localization ?? new StudioLocalization();
        root = emptyRoot;
    }

    /// <summary>Draws the preview for <paramref name="asset"/>, or nothing when no provider matches.</summary>
    public void Draw(Gui gui, Asset? asset)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var provider = asset is null ? null : catalog.GetProvider(asset.GetType());
        if (provider is null || asset is null || !Prepare(gui, asset, provider))
        {
            return;
        }

        var height = ThemeTokens.Current.Scale(previewHeight);
        using (gui.Node(-1, height, "inspector/asset/preview").ExpandWidth().Enter())
        {
            if (provider is IScenePreviewProvider)
            {
                Navigate(gui);
            }

            if (gui.Pass == Pass.Pass2Render)
            {
                Advance(gui);
                Render(gui, gui.CurrentNode.Rect, asset, provider, gui.Time.DeltaTime);
            }
        }

        DrawPlayback(gui);
    }

    // Built in the first pass, so both passes lay out the same controls.
    bool Prepare(Gui gui, Asset asset, IAssetPreviewProvider provider)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            if (!EnsureService())
            {
                return false;
            }

            root = SceneRoot(asset, provider);
        }

        return service is not null;
    }

    bool EnsureService()
    {
        if (service is not null)
        {
            return true;
        }

        try
        {
            service = new SceneViewerService(vulkan, assets, initialSize, initialSize) { ClearColor = Vector4.Zero };
            assets.AssetReimported += OnReimported;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    void Render(Gui gui, Rect rect, Asset asset, IAssetPreviewProvider provider, float deltaTime)
    {
        var svc = service!;
        var texture = provider is ITexturePreviewProvider textureProvider
            ? textureProvider.GetPreviewTexture(asset, vulkan, assets)
            : null;
        if (texture is not null)
        {
            rect = Fit(rect, texture.Width, texture.Height);
        }

        var width = (uint)MathF.Round(rect.W);
        var height = (uint)MathF.Round(rect.H);
        if (width == 0 || height == 0)
        {
            return;
        }

        // Resize drops the overlay, so it is assigned after.
        svc.Resize(width, height);
        svc.OverlayTexture = texture;
        Aim(svc, provider, (float)width / height);
        svc.Render(root, deltaTime);
        DrawFrame(gui, rect, svc);
    }

    void Aim(SceneViewerService svc, IAssetPreviewProvider provider, float aspect)
    {
        if (scene is null || provider is not IScenePreviewProvider)
        {
            return;
        }

        if (playback is { } state)
        {
            orbit.Frame(state.FramingBounds);
        }

        orbit.Apply(svc.Camera, aspect);
    }

    void DrawFrame(Gui gui, Rect rect, SceneViewerService svc)
    {
        if (pixels.Length != svc.Width * svc.Height * 4)
        {
            pixels = new byte[svc.Width * svc.Height * 4];
        }

        svc.CopyPixels(pixels);

        frame?.Dispose();
        frame = Snapshot(pixels, svc.Width, svc.Height);
        if (frame is not null)
        {
            gui.DrawImage(frame, rect);
        }
    }

    static Rect Fit(Rect area, uint width, uint height)
    {
        var scale = MathF.Min(area.W / width, area.H / height);
        var (w, h) = (width * scale, height * scale);
        return new Rect(area.X + (area.W - w) * 0.5f, area.Y + (area.H - h) * 0.5f, w, h);
    }

    Node SceneRoot(Asset asset, IAssetPreviewProvider provider)
    {
        if (provider is not IScenePreviewProvider sceneProvider)
        {
            playback = null;
            sceneAssetId = Guid.Empty;
            return emptyRoot;
        }

        if (reimported || sceneAssetId != asset.Id || sceneProviderType != provider.GetType())
        {
            BuildScene(asset, sceneProvider);
        }

        return scene!.Value.Root;
    }

    void BuildScene(Asset asset, IScenePreviewProvider provider)
    {
        reimported = false;
        if (sceneAssetId != asset.Id)
        {
            orbit.Reset();
        }

        scene?.OwnedResources?.Dispose();
        var built = provider.BuildPreview(asset, vulkan, assets);
        AssetPreviewServices.Initialize(built, vulkan, assets);
        scene = built;
        sceneAssetId = asset.Id;
        sceneProviderType = provider.GetType();
        playback = asset is ModelAsset ? ModelAnimationPreview.Create(built.Root, assets, asset.Id) : null;
        pendingClip = null;
        orbit.Frame(PreviewFraming.Bounds(built));
    }

    void OnReimported(Guid assetId)
    {
        if (assetId == sceneAssetId)
        {
            reimported = true;
        }
    }

    /// <summary>
    /// Wraps the read-back pixels as an image for this frame. The copy is what makes the buffer safe
    /// to overwrite on the next one; the GPU-shared path is the follow-up to this.
    /// </summary>
    static SKImage? Snapshot(byte[] buffer, uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return null;
        }

        var info = new SKImageInfo((int)width, (int)height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), info.RowBytes);
            return SKImage.FromPixelCopy(pixmap);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (service is not null)
        {
            assets.AssetReimported -= OnReimported;
        }

        scene?.OwnedResources?.Dispose();
        frame?.Dispose();
        service?.Dispose();
    }
}
