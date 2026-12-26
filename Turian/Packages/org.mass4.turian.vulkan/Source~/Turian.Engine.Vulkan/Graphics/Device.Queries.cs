namespace Turian.Engine.Core;

public unsafe partial class Device
{
    void SetupDebugMessenger()
    {
        if (!enableValidationLayers)
        {
            return;
        }

        if (!vk.TryGetInstanceExtension(instance, out debugUtils))
        {
            return;
        }

        DebugUtilsMessengerCreateInfoEXT createInfo = new();
        PopulateDebugMessengerCreateInfo(ref createInfo);

        if (
            debugUtils.CreateDebugUtilsMessenger(instance, in createInfo, null, out debugMessenger)
            != Result.Success
        )
        {
            throw new VulkanException("failed to set up debug messenger!");
        }
    }

    uint DebugCallback(
        DebugUtilsMessageSeverityFlagsEXT messageSeverity,
        DebugUtilsMessageTypeFlagsEXT messageTypes,
        DebugUtilsMessengerCallbackDataEXT* pCallbackData,
        void* pUserData
    )
    {
        ReportValidationMessage(logger, messageSeverity, Marshal.PtrToStringUTF8((nint)pCallbackData->PMessage));

        return Vk.False;
    }

    /// <summary>Decides whether validation runs, warning when it was requested but the layer is not installed.</summary>
    internal static bool ResolveValidation(bool requested, Func<bool> layerAvailable, ILogger logger)
    {
        if (!requested || layerAvailable())
        {
            return requested;
        }

        logger.LogWarning("Vulkan validation layers were requested but are not installed; running without them");
        return false;
    }

    /// <summary>Logs a validation report at the level matching its severity, dropping verbose chatter.</summary>
    internal static void ReportValidationMessage(ILogger logger, DebugUtilsMessageSeverityFlagsEXT severity, string? message)
    {
        if (severity.HasFlag(DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt))
        {
            logger.LogError("Vulkan validation: {Message}", message);
        }
        else if (severity.HasFlag(DebugUtilsMessageSeverityFlagsEXT.WarningBitExt))
        {
            logger.LogWarning("Vulkan validation: {Message}", message);
        }
    }

    SwapChainSupportDetails QuerySwapChainSupportInternal(PhysicalDevice candidatePhysicalDevice)
    {
        if (IsHeadless)
        {
            return new SwapChainSupportDetails { Formats = [], PresentModes = [] };
        }

        _ = khrSurface.GetPhysicalDeviceSurfaceCapabilities(
            candidatePhysicalDevice,
            surface,
            out var capabilities
        );

        return new SwapChainSupportDetails
        {
            Capabilities = capabilities,
            Formats = QuerySurfaceFormats(candidatePhysicalDevice),
            PresentModes = QueryPresentModes(candidatePhysicalDevice),
        };
    }

    SurfaceFormatKHR[] QuerySurfaceFormats(PhysicalDevice candidateDevice)
    {
        uint formatCount = 0;
        _ = khrSurface.GetPhysicalDeviceSurfaceFormats(candidateDevice, surface, ref formatCount, null);

        var formats = new SurfaceFormatKHR[formatCount];
        if (formats.Length > 0)
        {
            fixed (SurfaceFormatKHR* formatsPtr = formats)
            {
                _ = khrSurface.GetPhysicalDeviceSurfaceFormats(
                    candidateDevice,
                    surface,
                    ref formatCount,
                    formatsPtr
                );
            }
        }
        return formats;
    }

    PresentModeKHR[] QueryPresentModes(PhysicalDevice candidateDevice)
    {
        uint presentModeCount = 0;
        _ = khrSurface.GetPhysicalDeviceSurfacePresentModes(
            candidateDevice,
            surface,
            ref presentModeCount,
            null
        );

        var modes = new PresentModeKHR[presentModeCount];
        if (modes.Length > 0)
        {
            fixed (PresentModeKHR* modesPtr = modes)
            {
                _ = khrSurface.GetPhysicalDeviceSurfacePresentModes(
                    candidateDevice,
                    surface,
                    ref presentModeCount,
                    modesPtr
                );
            }
        }
        return modes;
    }

    QueueFamilyIndices FindQueueFamiliesInternal(PhysicalDevice candidateDevice)
    {
        var indices = new QueueFamilyIndices();

        uint queueFamilityCount = 0;
        vk.GetPhysicalDeviceQueueFamilyProperties(candidateDevice, ref queueFamilityCount, null);

        var queueFamilies = new QueueFamilyProperties[queueFamilityCount];
        fixed (QueueFamilyProperties* queueFamiliesPtr = queueFamilies)
        {
            vk.GetPhysicalDeviceQueueFamilyProperties(
                candidateDevice,
                ref queueFamilityCount,
                queueFamiliesPtr
            );
        }

        uint i = 0;
        foreach (var queueFamily in queueFamilies)
        {
            if (queueFamily.QueueFlags.HasFlag(QueueFlags.GraphicsBit))
            {
                indices.GraphicsFamily = i;
            }

            if (!IsHeadless)
            {
                _ = khrSurface.GetPhysicalDeviceSurfaceSupport(candidateDevice, i, surface, out var presentSupport);
                if (presentSupport)
                {
                    indices.PresentFamily = i;
                }
            }

            if (indices.IsComplete())
            {
                break;
            }

            i++;
        }

        // In headless mode, present family == graphics family (no real presentation)
        if (IsHeadless && indices.GraphicsFamily.HasValue)
        {
            indices.PresentFamily = indices.GraphicsFamily;
        }

        return indices;
    }

    bool IsDeviceSuitable(PhysicalDevice candidateDevice)
    {
        var indices = FindQueueFamiliesInternal(candidateDevice);

        var extensionsSupported = CheckDeviceExtensionsSupport(candidateDevice);

        var swapChainAdequate = IsHeadless; // headless doesn't need swapchain support
        if (!IsHeadless && extensionsSupported)
        {
            var swapChainSupport = QuerySwapChainSupportInternal(candidateDevice);
            swapChainAdequate =
                swapChainSupport.Formats.Length > 0 && swapChainSupport.PresentModes.Length > 0;
        }

        vk.GetPhysicalDeviceFeatures(candidateDevice, out var supportedFeatures);

        vk.GetPhysicalDeviceProperties(candidateDevice, out var properties);
        if (properties.ApiVersion < Vk.Version13)
        {
            Log.Logger.LogWarning(
                "Rejecting GPU '{DeviceName}': it supports Vulkan {Major}.{Minor} but the engine requires 1.3",
                GetStringFromBytePointer(properties.DeviceName, 50).Trim(),
                properties.ApiVersion >> 22,
                (properties.ApiVersion >> 12) & 0x3FF
            );
            return false;
        }

        PhysicalDeviceVulkan13Features vulkan13Features =
            new() { SType = StructureType.PhysicalDeviceVulkan13Features };

        PhysicalDeviceFeatures2 deviceFeatures2 =
            new() { SType = StructureType.PhysicalDeviceFeatures2, PNext = &vulkan13Features };

        vk.GetPhysicalDeviceFeatures2(candidateDevice, &deviceFeatures2);

        return indices.IsComplete()
               && extensionsSupported
               && swapChainAdequate
               && supportedFeatures.SamplerAnisotropy
               && supportedFeatures.ImageCubeArray
               && vulkan13Features.Synchronization2
               && vulkan13Features.DynamicRendering;
    }

    bool CheckDeviceExtensionsSupport(PhysicalDevice candidateDevice) =>
        requiredDeviceExtensions.All(AvailableDeviceExtensions(candidateDevice).Contains);

    bool SupportsMeshShading(PhysicalDevice candidateDevice)
    {
        if (!AvailableDeviceExtensions(candidateDevice).Contains(meshShaderExtension))
        {
            return false;
        }

        var meshFeatures = new PhysicalDeviceMeshShaderFeaturesEXT
        {
            SType = StructureType.PhysicalDeviceMeshShaderFeaturesExt
        };
        var features2 = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &meshFeatures };
        vk.GetPhysicalDeviceFeatures2(candidateDevice, &features2);
        return meshFeatures.TaskShader && meshFeatures.MeshShader;
    }

    HashSet<string?> AvailableDeviceExtensions(PhysicalDevice candidateDevice)
    {
        uint extentionsCount = 0;
        _ = vk.EnumerateDeviceExtensionProperties(candidateDevice, (byte*)null, ref extentionsCount, null);

        var availableExtensions = new ExtensionProperties[extentionsCount];
        fixed (ExtensionProperties* availableExtensionsPtr = availableExtensions)
        {
            _ = vk.EnumerateDeviceExtensionProperties(
                candidateDevice,
                (byte*)null,
                ref extentionsCount,
                availableExtensionsPtr
            );
        }

        return [.. availableExtensions.Select(static extension => Marshal.PtrToStringAnsi((IntPtr)extension.ExtensionName))];
    }

    string[] GetRequiredExtensions()
    {
        if (IsHeadless)
        {
            return enableValidationLayers ? [ExtDebugUtils.ExtensionName] : [];
        }

        string[] extensions = [.. surfaceHost!.RequiredInstanceExtensions];

        if (enableValidationLayers)
        {
            return [.. extensions, ExtDebugUtils.ExtensionName];
        }

        return extensions;
    }

    bool CheckValidationLayerSupport()
    {
        uint layerCount = 0;
        _ = vk.EnumerateInstanceLayerProperties(ref layerCount, null);
        var availableLayers = new LayerProperties[layerCount];
        fixed (LayerProperties* availableLayersPtr = availableLayers)
        {
            _ = vk.EnumerateInstanceLayerProperties(ref layerCount, availableLayersPtr);
        }

        var availableLayerNames = availableLayers
                                  .Select(static layer => Marshal.PtrToStringAnsi((IntPtr)layer.LayerName))
                                  .ToHashSet();

        return validationLayers.All(availableLayerNames.Contains);
    }

    static readonly SampleCountFlags[] SampleCountCandidates =
    [
        SampleCountFlags.Count64Bit,
        SampleCountFlags.Count32Bit,
        SampleCountFlags.Count16Bit,
        SampleCountFlags.Count8Bit,
        SampleCountFlags.Count4Bit,
        SampleCountFlags.Count2Bit
    ];

    /// <summary>The highest sample count the device supports that is at most <paramref name="requested"/>.</summary>
    /// <param name="requested">The sample count asked for; a non-power-of-two falls to the next lower count.</param>
    /// <param name="supported">The sample counts the device's color and depth attachments both support.</param>
    /// <returns>The chosen count, or 1× when nothing higher is supported.</returns>
    internal static SampleCountFlags ClampSampleCount(int requested, SampleCountFlags supported)
    {
        foreach (var candidate in SampleCountCandidates)
        {
            if ((uint)candidate <= (uint)requested && supported.HasFlag(candidate))
            {
                return candidate;
            }
        }

        return SampleCountFlags.Count1Bit;
    }

    SampleCountFlags GetMaxUsableSampleCount(int requested)
    {
        vk.GetPhysicalDeviceProperties(physicalDevice, out var physicalDeviceProperties);

        var counts =
            physicalDeviceProperties.Limits.FramebufferColorSampleCounts
            & physicalDeviceProperties.Limits.FramebufferDepthSampleCounts;

        return ClampSampleCount(requested, counts);
    }

    Format FindSupportedFormat(
        IEnumerable<Format> candidates,
        ImageTiling tiling,
        FormatFeatureFlags features
    )
    {
        foreach (var format in candidates)
        {
            vk.GetPhysicalDeviceFormatProperties(physicalDevice, format, out var props);

            if (tiling == ImageTiling.Linear && (props.LinearTilingFeatures & features) == features)
            {
                return format;
            }
            else if (
                tiling == ImageTiling.Optimal
                && (props.OptimalTilingFeatures & features) == features
            )
            {
                return format;
            }
        }

        throw new VulkanException("failed to find supported format!");
    }

    /// <summary>Destroys the command pool, logical device, surface, debug messenger and instance, in that order.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        vk.DestroyCommandPool(device, commandPool, null);
        vk.DestroyDevice(device, null);
        DestroySurface();
        if (debugMessenger.Handle != 0)
        {
            debugUtils.DestroyDebugUtilsMessenger(instance, debugMessenger, null);
        }

        vk.DestroyInstance(instance, null);
        GC.SuppressFinalize(this);
    }
}
