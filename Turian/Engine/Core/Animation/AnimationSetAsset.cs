namespace Turian.Engine.Core;

/// <summary>A point in a clip that raises an event when playback crosses it.</summary>
[PublicAPI]
public sealed class AnimationEventMarker
{
    /// <summary>Gets or sets the time in seconds from the clip's start.</summary>
    public float Time { get; set; }

    /// <summary>Gets or sets the event raised.</summary>
    public DataAssetReference<AnimationEventAsset>? Event { get; set; }

    /// <summary>Makes a marker for a code-authored event.</summary>
    /// <typeparam name="TEvent">The event's key.</typeparam>
    /// <param name="time">The time in seconds.</param>
    /// <returns>The marker.</returns>
    public static AnimationEventMarker Of<TEvent>(float time) where TEvent : class, IAnimationEventKey =>
        new() { Time = time, Event = new DataAssetReference<AnimationEventAsset>(LayerKeyIdentity<TEvent>.Id) };
}

/// <summary>The clip one character plays for one animation key, and how it plays it.</summary>
[PublicAPI]
public sealed class AnimationSetEntry
{
    /// <summary>Gets or sets the identity gameplay selects this entry by.</summary>
    public DataAssetReference<AnimationKeyAsset>? Key { get; set; }

    /// <summary>Gets or sets the clip.</summary>
    public AssetReference<AnimationClipAsset>? Clip { get; set; }

    /// <summary>Gets or sets a clip to use instead of <see cref="Clip"/>, for clips made in code.</summary>
    [JsonIgnore]
    public AnimationClipAsset? ClipInstance { get; set; }

    /// <summary>Gets or sets the property tracks played in step with the clip, or alone when there is no clip.</summary>
    public DataAssetReference<PropertyAnimationAsset>? Properties { get; set; }

    /// <summary>Gets or sets tracks to use instead of <see cref="Properties"/>, for tracks made in code.</summary>
    [JsonIgnore]
    public PropertyAnimationAsset? PropertiesInstance { get; set; }

    /// <summary>Gets or sets whether the clip repeats.</summary>
    public bool Loop { get; set; } = true;

    /// <summary>Gets or sets the playback rate, multiplied by the animator's.</summary>
    public float Speed { get; set; } = 1f;

    /// <summary>Gets or sets how long the animator blends into this entry, in seconds.</summary>
    public float FadeSeconds { get; set; } = 0.2f;

    /// <summary>Gets or sets the events raised while the clip plays.</summary>
    public List<AnimationEventMarker> Events { get; set; } = [];

    internal bool HasClip => ClipInstance is not null || Clip is { IsEmpty: false };

    internal bool HasProperties => PropertiesInstance is not null || Properties is { IsEmpty: false };
}

/// <summary>Maps animation keys to one character's clips, so the same gameplay drives many characters.</summary>
[CreateAssetMenu(fileName: "AnimationSet", path: "Animation/Set")]
[TypeId("70a03a20-0fd7-4e85-a3a6-08e021ede7a8")]
[PublicAPI]
public sealed class AnimationSetAsset : DataAsset
{
    // Bounds a base chain that loops back on itself.
    const int maxDepth = 16;

    Dictionary<Guid, AnimationSetEntry>? lookup;

    /// <summary>
    /// Gets or sets the entries. Call <see cref="DataAsset.NotifyChanged"/> after editing the list in place.
    /// </summary>
    public List<AnimationSetEntry> Entries { get; set; } = [];

    /// <summary>Gets or sets the set searched for keys this one has no clip for.</summary>
    public AnimationSetAsset? Base { get; set; }

    /// <summary>Adds an entry for a code-authored key.</summary>
    /// <typeparam name="TKey">The key.</typeparam>
    /// <param name="clip">The clip.</param>
    /// <returns>The entry, for further settings.</returns>
    public AnimationSetEntry Add<TKey>(AssetReference<AnimationClipAsset> clip) where TKey : class, IAnimationKey
    {
        ArgumentNullException.ThrowIfNull(clip);
        return Add(new AnimationSetEntry { Key = new(LayerKeyIdentity<TKey>.Id), Clip = clip });
    }

    /// <summary>Adds an entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The same entry.</returns>
    public AnimationSetEntry Add(AnimationSetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Entries.Add(entry);
        lookup = null;
        return entry;
    }

    /// <summary>Finds the entry of a designer-authored key, here or in <see cref="Base"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The entry, or <c>null</c>.</returns>
    public AnimationSetEntry? Find(AnimationKeyAsset key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Find(key.Id);
    }

    /// <summary>Finds the entry of a code-authored key, here or in <see cref="Base"/>.</summary>
    /// <typeparam name="TKey">The key.</typeparam>
    /// <returns>The entry, or <c>null</c>.</returns>
    public AnimationSetEntry? Find<TKey>() where TKey : class, IAnimationKey => Find(LayerKeyIdentity<TKey>.Id);

    internal AnimationSetEntry? Find(Guid key)
    {
        var set = this;
        for (var depth = 0; set is not null && depth < maxDepth; depth++, set = set.Base)
        {
            if (set.Lookup().TryGetValue(key, out var entry))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>Lists missing or repeated keys, missing clips and base cycles.</summary>
    /// <returns>One message per problem.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        var keys = new HashSet<Guid>();
        for (var i = 0; i < Entries.Count; i++)
        {
            CheckEntry(i, keys, errors);
        }

        if (HasBaseCycle())
        {
            errors.Add("The base sets form a cycle.");
        }

        return errors;
    }

    void CheckEntry(int i, HashSet<Guid> keys, List<string> errors)
    {
        var entry = Entries[i];
        if (entry.Key is not { IsEmpty: false } key)
        {
            errors.Add($"Entry {i} has no key.");
        }
        else if (!keys.Add(key.AssetId))
        {
            errors.Add($"Entry {i} repeats key {key.AssetId}.");
        }

        if (!entry.HasClip && !entry.HasProperties)
        {
            errors.Add($"Entry {i} has no clip.");
        }
    }

    bool HasBaseCycle()
    {
        var seen = new HashSet<AnimationSetAsset>(ReferenceEqualityComparer.Instance);
        for (var set = this; set is not null; set = set.Base)
        {
            if (!seen.Add(set))
            {
                return true;
            }
        }

        return false;
    }

    internal override void ResetRuntime()
    {
        base.ResetRuntime();
        lookup = null;
    }

    Dictionary<Guid, AnimationSetEntry> Lookup()
    {
        if (lookup is not null)
        {
            return lookup;
        }

        Changed -= Invalidate;
        Changed += Invalidate;
        lookup = [];
        foreach (var entry in Entries)
        {
            if (entry.Key is { IsEmpty: false } key && (entry.HasClip || entry.HasProperties))
            {
                lookup.TryAdd(key.AssetId, entry);
            }
        }

        return lookup;
    }

    void Invalidate(DataAsset asset, string member) => lookup = null;
}
