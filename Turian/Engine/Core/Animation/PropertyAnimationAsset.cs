using System.Linq.Expressions;

namespace Turian.Engine.Core;

/// <summary>Keyframes that drive component properties, played in step with an animation set entry's clip.</summary>
[CreateAssetMenu(fileName: "PropertyAnimation", path: "Animation/Property Animation")]
[TypeId("a3be6d29-ac51-42d7-9f31-8a1af607e27e")]
[PublicAPI]
public sealed class PropertyAnimationAsset : DataAsset
{
    /// <summary>Gets or sets the length in seconds, used when the entry playing it has no clip.</summary>
    public float Duration { get; set; } = 1f;

    /// <summary>Gets or sets the tracks.</summary>
    public List<PropertyTrack> Tracks { get; set; } = [];

    /// <summary>Adds a track.</summary>
    /// <param name="track">The track.</param>
    /// <returns>The same track.</returns>
    public PropertyTrack Add(PropertyTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        Tracks.Add(track);
        return track;
    }

    /// <summary>Lists tracks whose component type or member cannot be animated.</summary>
    /// <returns>One message per problem.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        for (var i = 0; i < Tracks.Count; i++)
        {
            var track = Tracks[i];
            if (!TypeRegistry.TryGetType(track.ComponentType, out var type) || type is null)
            {
                errors.Add($"Track {i} has unknown component type {track.ComponentType}.");
            }
            else if (!type.IsAbstract && PropertyMembers.Find(type, track.Member) is null)
            {
                errors.Add($"Track {i}: {type.Name} has no animatable member {track.Member}.");
            }
        }

        return errors;
    }
}

/// <summary>A value at a point in time; scalars use X, colors are RGBA and quaternions XYZW.</summary>
[PublicAPI]
public sealed class PropertyKey
{
    /// <summary>Gets or sets the time in seconds.</summary>
    public float Time { get; set; }

    // shortcut: every value type is stored as four floats, so double and large int keys lose precision.
    /// <summary>Gets or sets the value; booleans are true from 0.5, enums hold the numeric value.</summary>
    public Vector4 Value { get; set; }

    /// <summary>Gets or sets the incoming tangent per second, for cubic splines.</summary>
    public Vector4 InTangent { get; set; }

    /// <summary>Gets or sets the outgoing tangent per second, for cubic splines.</summary>
    public Vector4 OutTangent { get; set; }
}

/// <summary>The keys of one property of one component under an animator.</summary>
[PublicAPI]
public class PropertyTrack
{
    /// <summary>Gets or sets the TypeId of the component that has the property.</summary>
    public Guid ComponentType { get; set; }

    /// <summary>Gets or sets the property's name, picked in the Inspector or taken from an expression.</summary>
    public string Member { get; set; } = string.Empty;

    /// <summary>Gets or sets the slot of the target node; a bone wins over it, and neither means the animator's node.
    /// </summary>
    public DataAssetReference<AnimationSlotAsset>? Slot { get; set; }

    /// <summary>Gets or sets the humanoid bone that is the target node.</summary>
    public HumanoidBone? Bone { get; set; }

    /// <summary>Gets or sets how values between keys are found; booleans, integers and enums always step.</summary>
    public AnimationInterpolation Interpolation { get; set; } = AnimationInterpolation.Linear;

    /// <summary>Gets or sets the keys.</summary>
    public List<PropertyKey> Keys { get; set; } = [];

    /// <summary>Makes a track for a property picked by expression, such as <c>l => l.Intensity</c>.</summary>
    /// <typeparam name="TComponent">The component.</typeparam>
    /// <typeparam name="TValue">The property's type.</typeparam>
    /// <param name="member">Selects the property.</param>
    /// <returns>The track, taking keys of the property's type.</returns>
    /// <exception cref="ArgumentException">The expression is not an animatable property.</exception>
    public static PropertyTrack<TValue> For<TComponent, TValue>(Expression<Func<TComponent, TValue>> member)
        where TComponent : Component
        where TValue : struct
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Body is not MemberExpression { Member: PropertyInfo property } body
            || body.Expression != member.Parameters[0]
            || !PropertyMembers.Supports(typeof(TValue)))
        {
            throw new ArgumentException($"{member} is not an animatable property.", nameof(member));
        }

        return new PropertyTrack<TValue>
        {
            ComponentType = TypeRegistry.GetIdOrThrow(typeof(TComponent)),
            Member = property.Name,
        };
    }

    // Cubic tangents and both neighbours are found without sorting, so keys may be in any order.
    internal Vector4 Evaluate(float time, bool step, bool rotation)
    {
        var (before, after) = Around(time);
        if (before is null || after is null)
        {
            return (before ?? after)!.Value;
        }

        if (step || Interpolation == AnimationInterpolation.Step)
        {
            return before.Value;
        }

        var span = after.Time - before.Time;
        var t = (time - before.Time) / span;
        return Interpolation == AnimationInterpolation.Linear
            ? Linear(before, after, t, rotation)
            : Cubic(before, after, t, span, rotation);
    }

    // The latest key at or before the time and the earliest one after it.
    (PropertyKey? Before, PropertyKey? After) Around(float time)
    {
        PropertyKey? before = null;
        PropertyKey? after = null;
        for (var i = 0; i < Keys.Count; i++)
        {
            var key = Keys[i];
            if (key.Time <= time)
            {
                before = before is null || key.Time >= before.Time ? key : before;
            }
            else
            {
                after = after is null || key.Time < after.Time ? key : after;
            }
        }

        return (before, after);
    }

    static Vector4 Linear(PropertyKey before, PropertyKey after, float t, bool rotation) => rotation
        ? Pack(Quaternion.Slerp(Unpack(before.Value), Unpack(after.Value), t))
        : Vector4.Lerp(before.Value, after.Value, t);

    static Vector4 Cubic(PropertyKey before, PropertyKey after, float t, float span, bool rotation)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        var value = (before.Value * ((2 * t3) - (3 * t2) + 1))
            + (before.OutTangent * (span * (t3 - (2 * t2) + t)))
            + (after.Value * ((-2 * t3) + (3 * t2)))
            + (after.InTangent * (span * (t3 - t2)));
        return rotation ? Pack(Quaternion.Normalize(Unpack(value))) : value;
    }

    internal static Quaternion Unpack(Vector4 v) => new(v.X, v.Y, v.Z, v.W);

    internal static Vector4 Pack(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
}

/// <summary>A code-authored track that takes keys of its property's type.</summary>
/// <typeparam name="TValue">The property's type.</typeparam>
[PublicAPI]
public sealed class PropertyTrack<TValue> : PropertyTrack where TValue : struct
{
    /// <summary>Adds a key.</summary>
    /// <param name="time">The time in seconds.</param>
    /// <param name="value">The value.</param>
    /// <returns>This track.</returns>
    public PropertyTrack<TValue> Key(float time, TValue value)
    {
        Keys.Add(new PropertyKey { Time = time, Value = PropertyValues.Pack(value) });
        return this;
    }

    /// <summary>Targets the node of a code-authored slot.</summary>
    /// <typeparam name="TSlot">The slot.</typeparam>
    /// <returns>This track.</returns>
    public PropertyTrack<TValue> On<TSlot>() where TSlot : class, IAnimationSlotKey
    {
        Slot = new DataAssetReference<AnimationSlotAsset>(LayerKeyIdentity<TSlot>.Id);
        return this;
    }

    /// <summary>Targets a humanoid bone.</summary>
    /// <param name="bone">The bone.</param>
    /// <returns>This track.</returns>
    public PropertyTrack<TValue> On(HumanoidBone bone)
    {
        Bone = bone;
        return this;
    }

    /// <summary>Sets how values between keys are found.</summary>
    /// <param name="interpolation">The interpolation.</param>
    /// <returns>This track.</returns>
    public PropertyTrack<TValue> Interpolate(AnimationInterpolation interpolation)
    {
        Interpolation = interpolation;
        return this;
    }
}
