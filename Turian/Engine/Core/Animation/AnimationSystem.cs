namespace Turian.Engine.Core;

/// <summary>
/// Advances every active <see cref="AnimatorComponent"/> once a frame, after <see cref="Component.OnUpdate"/> and
/// before <see cref="Component.OnLateUpdate"/> so late scripts see the posed skeleton, then runs every active
/// <see cref="AnimationConstraintComponent"/>.
/// </summary>
public sealed class AnimationSystem(ISceneManager scenes) : IGameLoopSubsystem
{
    readonly List<AnimatorComponent> animators = [];

    // Kept until the next frame, which begins by taking their adjustments back.
    readonly List<AnimationConstraintComponent> constraints = [];

    /// <inheritdoc />
    public GameLoopPhases Phases => GameLoopPhases.Update;

    /// <inheritdoc />
    public void Start()
    {
    }

    /// <inheritdoc />
    public void Stop()
    {
        animators.Clear();
        constraints.Clear();
    }

    /// <inheritdoc />
    public void Run(GameLoopPhase phase, in LoopTime time)
    {
        for (var i = constraints.Count - 1; i >= 0; i--)
        {
            constraints[i].Restore();
        }

        constraints.Clear();
        Collect(scenes.PersistentRoot, animators);

        // shortcut: LoadedScenes returns a copy, as in SceneTicker; use an allocation-free view when the scene
        // manager offers one.
        foreach (var scene in scenes.LoadedScenes)
        {
            Collect(scene.RootNode, animators);
        }

        foreach (var animator in animators)
        {
            animator.Advance((float)time.DeltaTime);
        }

        animators.Clear();

        // Collected now, because an animation event may have changed the scene.
        Collect(scenes.PersistentRoot, constraints);
        foreach (var scene in scenes.LoadedScenes)
        {
            Collect(scene.RootNode, constraints);
        }

        foreach (var constraint in constraints)
        {
            constraint.Evaluate((float)time.DeltaTime);
        }
    }

    static void Collect<T>(Node root, List<T> found) where T : Component
    {
        if (!root.IsActive)
        {
            return;
        }

        foreach (var node in root.EnsureSceneIndex().Nodes(SceneIndex.For<T>()))
        {
            if (!node.IsActiveInHierarchy)
            {
                continue;
            }

            var components = node.Components;
            for (var i = 0; i < components.Count; i++)
            {
                if (components[i] is T { IsActive: true } component)
                {
                    found.Add(component);
                }
            }
        }
    }
}
