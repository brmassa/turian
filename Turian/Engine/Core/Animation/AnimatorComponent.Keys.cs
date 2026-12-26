namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    /// <summary>Plays the entry of <see cref="Animations"/> for a designer-authored key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="fadeSeconds">How long to blend in; <c>null</c> takes the entry's setting.</param>
    /// <param name="restart">Whether to start over when the key is already on show.</param>
    /// <returns><c>false</c> when the set has no clip for the key; the current clip keeps playing.</returns>
    public bool Play(AnimationKeyAsset key, float? fadeSeconds = null, bool restart = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        return PlayKey(key.Id, key.Name, fadeSeconds, restart);
    }

    /// <summary>Plays the entry of <see cref="Animations"/> for a code-authored key.</summary>
    /// <typeparam name="TKey">The key.</typeparam>
    /// <param name="fadeSeconds">How long to blend in; <c>null</c> takes the entry's setting.</param>
    /// <param name="restart">Whether to start over when the key is already on show.</param>
    /// <returns><c>false</c> when the set has no clip for the key; the current clip keeps playing.</returns>
    public bool Play<TKey>(float? fadeSeconds = null, bool restart = false) where TKey : class, IAnimationKey =>
        PlayKey(LayerKeyIdentity<TKey>.Id, typeof(TKey).Name, fadeSeconds, restart);

    /// <summary>Plays the entry for a key identity that was read from typed data.</summary>
    /// <param name="key">The key's identity.</param>
    /// <param name="fadeSeconds">How long to blend in; <c>null</c> takes the entry's setting.</param>
    /// <param name="restart">Whether to start over when the key is already on show.</param>
    /// <returns><c>false</c> when the set has no clip for the key.</returns>
    protected internal bool Play(Guid key, float? fadeSeconds = null, bool restart = false) =>
        PlayKey(key, null, fadeSeconds, restart);

    /// <summary>Gets whether a designer-authored key is playing.</summary>
    /// <param name="key">The key.</param>
    /// <returns><c>true</c> while its clip is moving.</returns>
    public bool IsPlayingKey(AnimationKeyAsset key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return CurrentKey == key.Id && IsPlaying;
    }

    /// <summary>Gets whether a code-authored key is playing.</summary>
    /// <typeparam name="TKey">The key.</typeparam>
    /// <returns><c>true</c> while its clip is moving.</returns>
    public bool IsPlayingKey<TKey>() where TKey : class, IAnimationKey =>
        CurrentKey == LayerKeyIdentity<TKey>.Id && IsPlaying;

    /// <summary>Makes a player for a designer-authored key, for an <see cref="Evaluate"/> override.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The player, or <c>null</c> when the set has no clip for the key, which is logged once.</returns>
    protected AnimationClipPlayer? CreatePlayer(AnimationKeyAsset key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return CreateKeyPlayer(key.Id, key.Name);
    }

    /// <summary>Makes a player for a code-authored key.</summary>
    /// <typeparam name="TKey">The key.</typeparam>
    /// <returns>The player, or <c>null</c> when the set has no clip for the key.</returns>
    protected AnimationClipPlayer? CreatePlayer<TKey>() where TKey : class, IAnimationKey =>
        CreateKeyPlayer(LayerKeyIdentity<TKey>.Id, typeof(TKey).Name);

    /// <summary>Makes a player for a key identity that was read from typed data.</summary>
    /// <param name="key">The key's identity.</param>
    /// <returns>The player, or <c>null</c> when the set has no clip for the key.</returns>
    protected AnimationClipPlayer? CreatePlayer(Guid key) => CreateKeyPlayer(key, null);

    /// <summary>Makes a player for a clip outside the set; it has no events.</summary>
    /// <param name="clip">The clip.</param>
    /// <returns>The player.</returns>
    protected AnimationClipPlayer CreatePlayer(AnimationClipAsset clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return new AnimationClipPlayer(this, clip, null, Guid.Empty);
    }

    bool PlayKey(Guid key, string? name, float? fadeSeconds, bool restart)
    {
        if (!restart && engaged && current?.Key == key && key != Guid.Empty)
        {
            return true;
        }

        if (CreateKeyPlayer(key, name) is not { } player)
        {
            return false;
        }

        Start(player, fadeSeconds ?? player.Entry!.FadeSeconds);
        return true;
    }

    AnimationClipPlayer? CreateKeyPlayer(Guid key, string? name)
    {
        var entry = Animations?.Find(key);
        if (ClipOf(entry) is { } clip)
        {
            return new AnimationClipPlayer(this, clip, entry, key);
        }

        ReportMissingKey(key, name);
        return null;
    }

    AnimationClipAsset? ClipOf(AnimationSetEntry? entry) =>
        entry?.ClipInstance ?? LoadClip(entry?.Clip?.AssetId ?? Guid.Empty) ?? PropertyClip(entry);

    void ReportMissingKey(Guid key, string? name)
    {
        if (reported.Add(key))
        {
            Log.Logger.LogWarning("Animator on {Node} has no clip for animation {Key} in set {Set}", Node?.Name,
                string.IsNullOrEmpty(name) ? key.ToString() : name, DescribeSet());
        }
    }

    string DescribeSet()
    {
        if (Animations is null)
        {
            return "(none)";
        }

        return Assets is { } assets && assets.TryGetAsset(Animations.Id, out var record) && record is not null
            ? record.SourceRelativePath
            : Animations.Id.ToString();
    }

    internal AnimationEventAsset? LoadEvent(Guid id) =>
        AssetLoader?.LoadContentAsync<AnimationEventAsset>(id).GetAwaiter().GetResult();
}
