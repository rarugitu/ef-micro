using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Building;

namespace Rarugitu.EfMicro.Internal;

/// <summary>
/// Fills collection navigations when results are fixed up (Include, REL-2/REL-3). Uses the generated
/// <see cref="GeneratedCollectionFactory"/> when available (AOT-safe for every supported shape, see its remarks).
/// Without generated code it adds to an existing <see cref="IList"/> instance, or creates the collection by reflection,
/// which needs dynamic code for generic shapes (JIT only).
/// </summary>
internal static class NavigationCollections
{
    /// <summary>
    /// Makes the collection navigation on <paramref name="instance"/> hold <paramref name="items"/>: adds them to the existing
    /// collection when it can be added to, otherwise creates a new collection and assigns it.
    /// </summary>
    public static void Populate(INavigation navigation, object instance, IReadOnlyList<object> items)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(items);
        if (!navigation.IsCollection)
        {
            throw new ArgumentException($"EF Micro: '{navigation}' is not a collection navigation.", nameof(navigation));
        }

        var accessor = navigation.Accessor;
        var existing = accessor.GetValue(instance);
        var factory = (accessor as GeneratedPropertyAccessor)?.Collection
                      ?? GeneratedCodeRegistry.FindEntity(navigation.DeclaringEntityType.ClrType)?.FindAccessor(navigation.Name)?.Collection;

        if (existing is not null && TryAddAll(factory, existing, items))
        {
            return;
        }

        if (!accessor.CanSet)
        {
            throw new InvalidOperationException(
                $"EF Micro: the collection navigation '{navigation}' is null or cannot be added to, and it has no setter. "
                + "Initialize it with a mutable collection (for example '= [];') or add a setter.");
        }

        accessor.SetValue(instance, factory?.Create(items) ?? CreateByReflection(navigation, items));
    }

    private static bool TryAddAll(GeneratedCollectionFactory? factory, object existing, IReadOnlyList<object> items)
    {
        if (items.Count == 0)
        {
            return true;
        }

        if (factory is not null)
        {
            foreach (var item in items)
            {
                if (!factory.TryAdd(existing, item))
                {
                    return false;
                }
            }

            return true;
        }

        if (existing is IList { IsFixedSize: false, IsReadOnly: false } list)
        {
            foreach (var item in items)
            {
                list.Add(item);
            }

            return true;
        }

        return false;
    }

    private static object CreateByReflection(INavigation navigation, IReadOnlyList<object> items)
    {
        var type = navigation.ClrType;
        if (type.IsArray)
        {
            var array = Array.CreateInstanceFromArrayType(type, items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                array.SetValue(items[i], i);
            }

            return array;
        }

        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            throw NoGeneratedCode(navigation);
        }

        if (!TypeDiscovery.TryGetCollectionElementType(type, out var elementType))
        {
            throw NoGeneratedCode(navigation);
        }

        var definition = type.GetGenericTypeDefinition();
        var concrete = definition == typeof(HashSet<>) || definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>)
            ? typeof(HashSet<>)
            : definition == typeof(System.Collections.ObjectModel.Collection<>) || definition == typeof(System.Collections.ObjectModel.ObservableCollection<>)
                ? definition
                : typeof(List<>);
        return CreateGeneric(concrete, elementType, items);
    }

    private static InvalidOperationException NoGeneratedCode(INavigation navigation)
        => new(
            $"EF Micro: cannot create the collection for '{navigation}' of type '{navigation.ClrType.Name}' without generated code. "
            + "Reference the EF Micro source generator (it ships in the Rarugitu.EfMicro package) or initialize the collection in the entity.");

    [RequiresDynamicCode("Creates a generic collection for a runtime element type; callers check RuntimeFeature.IsDynamicCodeSupported.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "The collection definitions have unannotated type parameters.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "The parameterless constructors of the collection definitions are kept by DynamicDependency.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The Add methods of the collection definitions are kept by DynamicDependency.")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods, typeof(List<>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods, typeof(HashSet<>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods, typeof(System.Collections.ObjectModel.Collection<>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods, typeof(System.Collections.ObjectModel.ObservableCollection<>))]
    private static object CreateGeneric(Type definition, Type elementType, IReadOnlyList<object> items)
    {
        var type = definition.MakeGenericType(elementType);
        var collection = Activator.CreateInstance(type)!;
        var add = type.GetMethod("Add", [elementType])!;
        foreach (var item in items)
        {
            add.Invoke(collection, [item]);
        }

        return collection;
    }
}
