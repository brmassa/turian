namespace Turian.Engine.Core;

/// <summary>What the probe pass reads of the gathered scene, and the state it restores after drawing the sky.</summary>
public partial class StandardRenderSystem
{
    /// <summary>The scene's environment, or null.</summary>
    internal EnvironmentComponent? Environment => renderList.Environment;

    /// <summary>The scene's active reflection probes.</summary>
    internal List<ReflectionProbeComponent> ReflectionProbes => renderList.ReflectionProbes;

    /// <summary>The scene's active irradiance volumes.</summary>
    internal List<IrradianceVolumeComponent> IrradianceVolumes => renderList.IrradianceVolumes;

    /// <summary>The database environment textures are read from.</summary>
    internal AssetDatabase Assets => materials.Assets;

    /// <summary>Counts the models a capture would draw, and those named by a component but not loaded yet.</summary>
    internal (int Loaded, int Pending) CountModels()
    {
        var loaded = renderList.InstancedModels.Count;
        var pending = 0;
        foreach (var component in renderList.Models)
        {
            if (component.ModelInstance is not null)
            {
                loaded++;
            }
            else if (component.ModelAssetId != Guid.Empty)
            {
                pending++;
            }
        }

        return (loaded, pending);
    }

    /// <summary>
    /// Binds the frame's sets again and forgets the bound pipeline and material, after a pass with another layout drew
    /// between <see cref="RecordOpaque"/> and <see cref="RecordBlended"/>.
    /// </summary>
    internal void RestoreMainState(CommandBuffer commandBuffer, DescriptorSet global, DescriptorSet lighting)
    {
        BindFrameSets(commandBuffer, global, lighting);
        mainState.Pipeline = null;
        mainState.Material = null;
        mainState.Model = null;
    }
}
