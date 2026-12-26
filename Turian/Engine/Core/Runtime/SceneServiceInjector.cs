namespace Turian.Engine.Core;

static class SceneServiceInjector
{
    static readonly ConcurrentDictionary<Type, (PropertyInfo Property, bool Optional)[]> Properties = new();

    internal static void ReleaseCollectible() => CollectibleAssemblies.RemoveReleased(Properties, static type => type);

    internal static void Inject(object instance, IServiceProvider? services, bool allowMissingServices)
    {
        if (services is null || TryInjectGenerated(instance, services, allowMissingServices))
        {
            return;
        }

        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            throw new InvalidOperationException($"No generated injection metadata for '{instance.GetType().FullName}'.");
        }

        InjectReflected(instance, services, allowMissingServices);
    }

    static bool TryInjectGenerated(object instance, IServiceProvider services, bool allowMissingServices)
    {
        if (instance is Component component && GeneratedComponentMetadata.TryGet(instance.GetType(), out var metadata))
        {
            metadata.Inject(component, services, allowMissingServices);
            return true;
        }

        if (instance is Node node && GeneratedNodeMetadata.TryGet(instance.GetType(), out var nodeMetadata))
        {
            nodeMetadata.Inject(node, services, allowMissingServices);
            return true;
        }

        return false;
    }

    static void InjectReflected(object instance, IServiceProvider services, bool allowMissingServices)
    {
        var properties = Properties.GetOrAdd(instance.GetType(), static type =>
            [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Select(static property => (Property: property, Attribute: property.GetCustomAttribute<InjectServiceAttribute>(inherit: true)))
                .Where(static entry => entry.Attribute is not null)
                .Select(static entry => (Declared(entry.Property), entry.Attribute!.Optional))]);

        foreach (var (property, optional) in properties)
        {
            InjectProperty(instance, property, optional || allowMissingServices, services);
        }
    }

    static void InjectProperty(object instance, PropertyInfo property, bool mayBeMissing, IServiceProvider services)
    {
        if (property.SetMethod is null || property.GetIndexParameters().Length != 0 ||
            !property.IsDefined(typeof(JsonIgnoreAttribute), inherit: true))
        {
            throw new InvalidOperationException(
                $"Injected property '{instance.GetType().FullName}.{property.Name}' must have a setter and [JsonIgnore].");
        }

        var service = services.GetService(property.PropertyType);
        if (service is null && !mayBeMissing)
        {
            throw new InvalidOperationException(
                $"Service '{property.PropertyType.FullName}' required by '{instance.GetType().FullName}' is not registered.");
        }

        property.SetValue(instance, service);
    }

    // Seen from a derived type, a property hides its private setter.
    static PropertyInfo Declared(PropertyInfo property) => property.SetMethod is null && property.DeclaringType is { } owner
        ? owner.GetProperty(property.Name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.DeclaredOnly) ?? property
        : property;
}
