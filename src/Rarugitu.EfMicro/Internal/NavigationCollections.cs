using System.Reflection;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Building;
using Rarugitu.EfMicro.Query.Execution;

namespace Rarugitu.EfMicro.Internal;

/// <summary>
/// Reads, fills and replaces one collection navigation when results are fixed up (Include, REL-2/REL-3), for every shape
/// the model accepts (see <see cref="GeneratedCollectionFactory"/>): <c>List&lt;T&gt;</c> and the interfaces it implements,
/// sets, <c>Collection&lt;T&gt;</c>, <c>ObservableCollection&lt;T&gt;</c> and arrays.
/// </summary>
/// <remarks>
/// Uses the generated <see cref="GeneratedCollectionFactory"/> when there is one; otherwise the same shapes are created by
/// shared generic code (<see cref="CollectionFactory"/>; entity types are reference types). A property without a setter
/// whose collection lives in a backing field of another type (<c>IReadOnlyCollection&lt;T&gt; Kids =&gt; _kids.AsReadOnly()</c>)
/// is read and written through the field, like EF Core's default field access.
/// </remarks>
internal sealed class NavigationCollectionAccessor
{
    private static readonly ConditionalWeakTable<INavigation, NavigationCollectionAccessor> Cache = new();

    private readonly INavigation _navigation;
    private readonly PropertyAccessor _accessor;
    private readonly FieldInfo? _field;
    private readonly Type _type;
    private readonly GeneratedCollectionFactory? _generated;
    private readonly CollectionFactory.Elements _elements;

    private NavigationCollectionAccessor(INavigation navigation)
    {
        _navigation = navigation;
        _accessor = navigation.Accessor;
        if (navigation.FieldInfo is { } field && (field.FieldType != navigation.ClrType || !_accessor.CanSet))
        {
            _field = field;
        }

        _type = _field?.FieldType ?? navigation.ClrType;
        var generated = (_accessor as GeneratedPropertyAccessor)?.Collection
                        ?? GeneratedCodeRegistry.FindEntity(navigation.DeclaringEntityType.ClrType)?.FindAccessor(navigation.Name)?.Collection;
        _generated = generated is not null && _type == navigation.ClrType ? generated : null;
        _elements = CollectionFactory.ForElement(navigation.TargetEntityType.ClrType);
    }

    public static NavigationCollectionAccessor For(INavigation navigation) => Cache.GetValue(navigation, static n => new NavigationCollectionAccessor(n));

    /// <summary>Whether a new collection is an array (written once the result is complete, see <see cref="NavigationCollectionState"/>).</summary>
    public bool CreatesArray => _type.IsArray;

    /// <summary>Whether the collection can be replaced (a setter, an init accessor or a backing field).</summary>
    public bool CanSet => _field is not null || _accessor.CanSet;

    public object? Get(object owner) => _field is not null ? _field.GetValue(owner) : _accessor.GetValue(owner);

    public void Set(object owner, object collection)
    {
        if (_field is not null)
        {
            _field.SetValue(owner, collection);
        }
        else
        {
            _accessor.SetValue(owner, collection);
        }
    }

    /// <summary>Adds to an existing collection; <see langword="false"/> for an array or a read-only collection.</summary>
    public bool TryAdd(object collection, object item) => _generated?.TryAdd(collection, item) ?? _elements.TryAdd(collection, item);

    /// <summary>Creates a collection of the navigation's (or backing field's) shape holding <paramref name="items"/>.</summary>
    public object Create(IReadOnlyList<object> items)
    {
        if (_generated is not null)
        {
            return _generated.Create(items);
        }

        if (_type.IsArray)
        {
            var array = Array.CreateInstanceFromArrayType(_type, items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                array.SetValue(items[i], i);
            }

            return array;
        }

        if (CollectionFactory.KindOf(_type) is not { } kind)
        {
            throw new InvalidOperationException(
                $"EF Micro: cannot create a collection of type '{ModelFinalizer.TypeName(_type)}' for the navigation '{_navigation}'. "
                + "Initialize it in the entity, or declare it as List<T>, ICollection<T>, HashSet<T>, Collection<T> or an array.");
        }

        var collection = _elements.Create(kind);
        foreach (var item in items)
        {
            _elements.Add(collection, item);
        }

        return collection;
    }

    /// <summary>Throws a clear error when the collection must be replaced (null, an array or read-only) but cannot be.</summary>
    public void EnsureCanSet(object? existing)
    {
        if (CanSet)
        {
            return;
        }

        throw new InvalidOperationException(
            existing is null
                ? $"EF Micro: the collection navigation '{_navigation}' is null and has no setter or backing field. Initialize it in the entity (for example '= [];') or add a setter (it can be private)."
                : $"EF Micro: the collection navigation '{_navigation}' holds a '{ModelFinalizer.TypeName(existing.GetType())}', which cannot be added to, and it has no setter or backing field to replace it. "
                  + "Initialize it with a mutable collection (for example 'new List<T>()') or add a setter (it can be private).");
    }
}
