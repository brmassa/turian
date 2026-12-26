using static Turian.Tests.AnimationTestRigs;

namespace Turian.Tests;

/// <summary>Checks how an animator follows the clips and skeletons it references in the asset database.</summary>
[Collection(SerialTests.Name)]
public sealed class AnimatorAssetTests : IDisposable
{
    readonly SkinnedModelRig rig = new();
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("turian-clips-");
    readonly IAssetLoader loader = Substitute.For<IAssetLoader>();
    readonly ServiceProvider services;

    /// <inheritdoc/>
    public AnimatorAssetTests() =>
        services = new ServiceCollection().AddSingleton(rig.Database).AddSingleton(loader).BuildServiceProvider();

    /// <inheritdoc/>
    public void Dispose()
    {
        services.Dispose();
        rig.Dispose();
        directory.Delete(recursive: true);
    }

    string Store(AnimationClipAsset clip)
    {
        var path = Path.Combine(directory.FullName, $"{clip.Id:N}.anim");
        Write(clip, path);
        clip.RelativePath = Path.Combine(directory.CreateSubdirectory("Assets").FullName, $"{clip.Id:N}.anim");
        Assert.True(rig.Database.RegisterAsset(clip, path));
        return path;
    }

    static void Write(AnimationClipAsset clip, string path)
    {
        using var stream = File.Create(path);
        clip.Write(stream);
    }

    sealed class Asking : AnimatorComponent
    {
        public AnimationClipPlayer? Ask(AnimationKeyAsset key) => CreatePlayer(key);
    }

    /// <summary>A key without a set gives no player.</summary>
    [Fact]
    public void AKeyWithoutASetGivesNoPlayer() =>
        Assert.Null(new Asking().Ask(new AnimationKeyAsset { Id = Guid.NewGuid(), Name = "Walk" }));

    (Node Root, AnimatorComponent Animator) Character()
    {
        var (root, animator) = Scene(Skeleton(["a"], [-1]));
        root.Awake(null, services);
        return (root, animator);
    }

    /// <summary>The referenced clip starts, follows a new reference and a reimport, and stops with a missing one.
    /// </summary>
    [Fact]
    public void TheReferencedClipIsFollowed()
    {
        var first = Hold(0, 1);
        var second = Hold(0, 2);
        first.Id = Guid.NewGuid();
        second.Id = Guid.NewGuid();
        Store(first);
        var path = Store(second);
        var (root, animator) = Character();
        animator.Clip = new AssetReference<AnimationClipAsset>(first.Id);

        animator.Advance(0.1f);
        Assert.Equal(1, root.Children[0].Position.X, 1e-5f);

        animator.Clip = new AssetReference<AnimationClipAsset>(second.Id);
        animator.Advance(0.1f);
        Assert.Equal(2, root.Children[0].Position.X, 1e-5f);

        var changed = Hold(0, 3);
        changed.Id = second.Id;
        Write(changed, path);
        rig.Database.NotifyAssetReimported(second.Id);
        animator.Advance(0.1f);
        Assert.Equal(3, root.Children[0].Position.X, 1e-5f);
        Assert.Equal(0.2f, animator.Time, 1e-5f);

        animator.Clip = new AssetReference<AnimationClipAsset>(Guid.NewGuid());
        animator.Advance(0.1f);
        Assert.Null(animator.CurrentClip);

        animator.Play(new AssetReference<AnimationClipAsset>(Guid.NewGuid()));
        Assert.Null(animator.CurrentClip);
        animator.Play(new AssetReference<AnimationClipAsset>(first.Id));
        Assert.NotNull(animator.CurrentClip);
    }

    /// <summary>A skeleton or clip file that cannot be read leaves the animator running.</summary>
    [Fact]
    public void UnreadableAssetsAreSkipped()
    {
        var broken = Hold(0, 1);
        broken.Id = Guid.NewGuid();
        File.WriteAllText(Store(broken), "not a clip");
        var (_, animator) = Character();
        animator.SkeletonInstance = null;
        animator.Skeleton = new AssetReference<SkeletonAsset>(Guid.NewGuid());
        animator.Clip = new AssetReference<AnimationClipAsset>(broken.Id);

        animator.Advance(0.1f);

        Assert.Null(animator.CurrentClip);
    }

    /// <summary>Property animations of a set are read through the loader; a missing one gives no clip.</summary>
    [Fact]
    public void PropertyAnimationsLoadThroughTheLoader()
    {
        var found = Guid.NewGuid();
        loader.LoadContentAsync<PropertyAnimationAsset>(found)
            .Returns(Task.FromResult<PropertyAnimationAsset?>(new PropertyAnimationAsset { Duration = 3 }));
        var (_, animator) = Character();
        var set = new AnimationSetAsset();
        var entry = new AnimationSetEntry
        {
            Key = new(Guid.NewGuid()),
            Properties = new DataAssetReference<PropertyAnimationAsset>(found),
        };
        set.Add(entry);
        var missing = new AnimationSetEntry
        {
            Key = new(Guid.NewGuid()),
            Properties = new DataAssetReference<PropertyAnimationAsset>(Guid.NewGuid()),
        };
        set.Add(missing);

        Assert.Equal(3, animator.LoadProperties(entry)!.Duration);
        Assert.Null(animator.LoadProperties(missing));
        Assert.Null(animator.LoadProperties(null));
        Assert.Null(animator.LoadEvent(Guid.NewGuid()));
    }
}
