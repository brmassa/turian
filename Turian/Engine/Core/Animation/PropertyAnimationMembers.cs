namespace Turian.Engine.Core;

/// <summary>
/// The component properties that can be animated. The source generator registers typed accessors for each component,
/// which also work in trimmed builds; other types are read once by reflection.
/// </summary>
[PublicAPI]
public static class PropertyMembers
{
    static readonly HashSet<Type> Supported =
    [
        typeof(float), typeof(double), typeof(int), typeof(bool),
        typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Color), typeof(Quaternion),
    ];

    static readonly ConditionalWeakTable<Type, Dictionary<string, PropertyMember>> Generated = [];
    static readonly ConditionalWeakTable<Type, Dictionary<string, PropertyMember>> Reflected = [];

    /// <summary>Registers typed access to a property; called by generated code.</summary>
    /// <typeparam name="TComponent">The component.</typeparam>
    /// <typeparam name="TValue">The property's type.</typeparam>
    /// <param name="name">The property's name.</param>
    /// <param name="get">Reads it.</param>
    /// <param name="set">Writes it.</param>
    public static void Register<TComponent, TValue>(string name, Func<TComponent, TValue> get,
        Action<TComponent, TValue> set)
        where TComponent : Component
        where TValue : struct =>
        Generated.GetOrCreateValue(typeof(TComponent))[name] = new PropertyMember<TComponent, TValue>(name, get, set);

    /// <summary>Gets whether properties of a type can be animated.</summary>
    /// <param name="type">The property type.</param>
    /// <returns><c>true</c> for numbers, booleans, enums, vectors, colors and quaternions.</returns>
    public static bool Supports(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.IsEnum || Supported.Contains(type);
    }

    /// <summary>Lists the animatable properties of a component type, by name.</summary>
    /// <param name="type">The component type.</param>
    /// <returns>The properties.</returns>
    public static IReadOnlyList<PropertyMember> Of(Type type) =>
        [.. Table(type).Values.OrderBy(static member => member.Name, StringComparer.Ordinal)];

    /// <summary>Finds an animatable property.</summary>
    /// <param name="type">The component type.</param>
    /// <param name="name">The property's name.</param>
    /// <returns>The property, or <c>null</c>.</returns>
    public static PropertyMember? Find(Type type, string name) => Table(type).GetValueOrDefault(name);

    static Dictionary<string, PropertyMember> Table(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        RuntimeHelpers.RunModuleConstructor(type.Module.ModuleHandle);
        return Generated.TryGetValue(type, out var table) ? table : Reflected.GetValue(type, Reflect);
    }

    // For assemblies built without the generator; a build without dynamic code has only the generated tables.
    static Dictionary<string, PropertyMember> Reflect(Type type)
    {
        var table = new Dictionary<string, PropertyMember>(StringComparer.Ordinal);
        if (!RuntimeFeature.IsDynamicCodeSupported || !typeof(Component).IsAssignableFrom(type))
        {
            return table;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (IsAnimatable(property))
            {
                table.TryAdd(property.Name, Accessor(type, property));
            }
        }

        return table;
    }

    static bool IsAnimatable(PropertyInfo property) =>
        property is { GetMethod.IsPublic: true, SetMethod.IsPublic: true }
        && property.GetIndexParameters().Length == 0
        && Supports(property.PropertyType)
        && property.GetCustomAttribute<JsonIgnoreAttribute>() is null;

    static PropertyMember Accessor(Type type, PropertyInfo property)
    {
        var member = typeof(PropertyMember<,>).MakeGenericType(type, property.PropertyType);
        return (PropertyMember)Activator.CreateInstance(member, BindingFlags.Instance | BindingFlags.NonPublic, null,
            [
                property.Name,
                property.GetMethod!.CreateDelegate(typeof(Func<,>).MakeGenericType(type, property.PropertyType)),
                property.SetMethod!.CreateDelegate(typeof(Action<,>).MakeGenericType(type, property.PropertyType)),
            ], null)!;
    }
}

/// <summary>One animatable property of a component type.</summary>
[PublicAPI]
public abstract class PropertyMember
{
    private protected PropertyMember(string name, Type valueType)
    {
        Name = name;
        ValueType = valueType;
    }

    /// <summary>Gets the property's name.</summary>
    public string Name { get; }

    /// <summary>Gets the property's type.</summary>
    public Type ValueType { get; }

    internal bool IsStep => ValueType == typeof(bool) || ValueType == typeof(int) || ValueType.IsEnum;

    internal bool IsRotation => ValueType == typeof(Quaternion);

    internal abstract PropertyChannel CreateChannel(Component target);
}

sealed class PropertyMember<TComponent, TValue> : PropertyMember
    where TComponent : Component
    where TValue : struct
{
    readonly Func<TComponent, TValue> get;
    readonly Action<TComponent, TValue> set;

    internal PropertyMember(string name, Func<TComponent, TValue> get, Action<TComponent, TValue> set)
        : base(name, typeof(TValue))
    {
        this.get = get;
        this.set = set;
    }

    internal override PropertyChannel CreateChannel(Component target) => new Channel(this, (TComponent)target);

    sealed class Channel(PropertyMember<TComponent, TValue> member, TComponent target)
        : PropertyChannel(member, target)
    {
        TValue original;

        protected override Vector4 Capture()
        {
            original = member.get(target);
            return PropertyValues.Pack(original);
        }

        protected override void Write(Vector4 value) => member.set(target, PropertyValues.Unpack<TValue>(value));

        internal override void Restore() => member.set(target, original);
    }
}

// Moves values in and out of the four floats keys are made of, without boxing.
static class PropertyValues
{
    internal static Vector4 Pack<T>(T value) where T : struct
    {
        if (typeof(T) == typeof(Vector2) || typeof(T) == typeof(Vector3) || typeof(T) == typeof(Vector4))
        {
            return PackVector(value);
        }

        if (typeof(T) == typeof(Quaternion) || typeof(T) == typeof(Color))
        {
            return PackRotationOrColor(value);
        }

        return new(PackScalar(value), 0, 0, 0);
    }

    static Vector4 PackVector<T>(T value) where T : struct
    {
        if (typeof(T) == typeof(Vector2))
        {
            return new(Unsafe.As<T, Vector2>(ref value), 0, 0);
        }

        return typeof(T) == typeof(Vector3)
            ? new(Unsafe.As<T, Vector3>(ref value), 0)
            : Unsafe.As<T, Vector4>(ref value);
    }

    static Vector4 PackRotationOrColor<T>(T value) where T : struct
    {
        if (typeof(T) == typeof(Quaternion))
        {
            return PropertyTrack.Pack(Unsafe.As<T, Quaternion>(ref value));
        }

        var color = Unsafe.As<T, Color>(ref value);
        return new(color.R, color.G, color.B, color.A);
    }

    static float PackScalar<T>(T value) where T : struct
    {
        if (typeof(T) == typeof(float))
        {
            return Unsafe.As<T, float>(ref value);
        }

        if (typeof(T) == typeof(double))
        {
            return (float)Unsafe.As<T, double>(ref value);
        }

        if (typeof(T) == typeof(int))
        {
            return Unsafe.As<T, int>(ref value);
        }

        if (typeof(T) == typeof(bool))
        {
            return Unsafe.As<T, bool>(ref value) ? 1 : 0;
        }

        return PackEnum(value);
    }

    static float PackEnum<T>(T value) where T : struct => Unsafe.SizeOf<T>() switch
    {
        1 => Unsafe.As<T, sbyte>(ref value),
        2 => Unsafe.As<T, short>(ref value),
        8 => Unsafe.As<T, long>(ref value),
        _ => Unsafe.As<T, int>(ref value),
    };

    internal static T Unpack<T>(Vector4 v) where T : struct
    {
        if (typeof(T) == typeof(Vector2) || typeof(T) == typeof(Vector3) || typeof(T) == typeof(Vector4))
        {
            return UnpackVector<T>(v);
        }

        if (typeof(T) == typeof(Quaternion) || typeof(T) == typeof(Color))
        {
            return UnpackRotationOrColor<T>(v);
        }

        return UnpackScalar<T>(v.X);
    }

    static T UnpackVector<T>(Vector4 v) where T : struct
    {
        if (typeof(T) == typeof(Vector2))
        {
            return As<Vector2, T>(new(v.X, v.Y));
        }

        return typeof(T) == typeof(Vector3) ? As<Vector3, T>(new(v.X, v.Y, v.Z)) : As<Vector4, T>(v);
    }

    static T UnpackRotationOrColor<T>(Vector4 v) where T : struct =>
        typeof(T) == typeof(Quaternion)
            ? As<Quaternion, T>(PropertyTrack.Unpack(v))
            : As<Color, T>(new(v.X, v.Y, v.Z, v.W));

    static T UnpackScalar<T>(float x) where T : struct
    {
        if (typeof(T) == typeof(float))
        {
            return As<float, T>(x);
        }

        if (typeof(T) == typeof(double))
        {
            return As<double, T>(x);
        }

        if (typeof(T) == typeof(int))
        {
            return As<int, T>((int)MathF.Round(x));
        }

        return typeof(T) == typeof(bool) ? As<bool, T>(x >= 0.5f) : UnpackEnum<T>(x);
    }

    static T UnpackEnum<T>(float x) where T : struct
    {
        var number = (long)MathF.Round(x);
        return Unsafe.SizeOf<T>() switch
        {
            1 => As<byte, T>(unchecked((byte)number)),
            2 => As<short, T>(unchecked((short)number)),
            8 => As<long, T>(number),
            _ => As<int, T>(unchecked((int)number)),
        };
    }

    static TTo As<TFrom, TTo>(TFrom value) => Unsafe.As<TFrom, TTo>(ref value);
}
