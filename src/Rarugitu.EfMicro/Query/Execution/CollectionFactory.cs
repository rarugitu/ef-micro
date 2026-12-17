using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>Creates the collection objects of collection projections and navigations, and adds elements to them.</summary>
internal static class CollectionFactory
{
    /// <summary>The concrete collection types EF Micro creates.</summary>
    internal enum Kind
    {
        List,
        HashSet,
        Collection,
        ObservableCollection,
    }

    /// <summary>Creates the collection of a collection projection (one kind) and adds elements to it.</summary>
    internal sealed class Accessor(Elements elements, Kind kind)
    {
        public object Create() => elements.Create(kind);

        public void Add(object collection, object? item) => elements.Add(collection, item);
    }

    /// <summary>Typed collection operations for one element type (implemented by generic code, <see cref="Elements{T}"/>).</summary>
    internal abstract class Elements
    {
        /// <summary>Creates an empty collection of <paramref name="kind"/>.</summary>
        public abstract object Create(Kind kind);

        public abstract void Add(object collection, object? item);

        /// <summary>
        /// Adds <paramref name="item"/> to an existing collection; <see langword="false"/> when it cannot be added to (an
        /// array, a read-only collection, or not a collection of this element type).
        /// </summary>
        public abstract bool TryAdd(object collection, object? item);
    }

    /// <summary>Lists and sets of <typeparamref name="T"/> (collection projections; any element type).</summary>
    private class Elements<T> : Elements
    {
        public override object Create(Kind kind)
            => kind switch
            {
                Kind.List => new List<T>(),
                Kind.HashSet => new HashSet<T>(),
                _ => throw new NotSupportedException($"EF Micro: collections of kind {kind} are created only for entity types."),
            };

        public override void Add(object collection, object? item) => ((ICollection<T>)collection).Add((T)item!);

        public override bool TryAdd(object collection, object? item)
        {
            if (collection is T[] || collection is not ICollection<T> { IsReadOnly: false } typed)
            {
                return false;
            }

            typed.Add((T)item!);
            return true;
        }
    }

    /// <summary>Also creates <see cref="Collection{T}"/> and <see cref="ObservableCollection{T}"/> (navigations of entity types).</summary>
    private sealed class ReferenceElements<T> : Elements<T>
        where T : class
    {
        public override object Create(Kind kind)
            => kind switch
            {
                Kind.Collection => new Collection<T>(),
                Kind.ObservableCollection => new ObservableCollection<T>(),
                _ => base.Create(kind),
            };
    }

    private static readonly ConcurrentDictionary<Type, Elements> Cache = new();

    /// <summary>
    /// An accessor for a projected collection of <paramref name="collectionType"/> (a list type, a set type, or an
    /// interface they implement) with elements of <paramref name="elementType"/>.
    /// </summary>
    public static Accessor For(Type collectionType, Type elementType)
    {
        if (collectionType.IsArray || KindOf(collectionType) is not { } kind)
        {
            throw new InvalidOperationException($"EF Micro: collections of type '{collectionType.Name}' are not supported; use List<T> or HashSet<T>.");
        }

        return new Accessor(ForElement(elementType), kind);
    }

    /// <summary>The collection operations for elements of <paramref name="elementType"/>.</summary>
    public static Elements ForElement(Type elementType) => Cache.GetOrAdd(elementType, static type => Create(type));

    /// <summary>
    /// The kind of collection created for a declared collection type: <see cref="List{T}"/> for list types and the
    /// interfaces it implements, <see cref="HashSet{T}"/> for set types, and the object-model collections themselves;
    /// <see langword="null"/> for any other type (arrays included).
    /// </summary>
    public static Kind? KindOf(Type collectionType)
    {
        if (!collectionType.IsGenericType)
        {
            return null;
        }

        var definition = collectionType.GetGenericTypeDefinition();
        if (definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>) || definition == typeof(IEnumerable<>)
            || definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>))
        {
            return Kind.List;
        }

        if (definition == typeof(HashSet<>) || definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>))
        {
            return Kind.HashSet;
        }

        if (definition == typeof(Collection<>))
        {
            return Kind.Collection;
        }

        return definition == typeof(ObservableCollection<>) ? Kind.ObservableCollection : null;
    }

    private static Elements Create(Type elementType)
    {
        if (elementType == typeof(string))
        {
            // Also roots the shared code that MakeReference runs for every other reference type.
            return MakeReferenceElements<string>();
        }

        if (!elementType.IsValueType)
        {
            return MakeReference(elementType);
        }

        if (elementType == typeof(int))
        {
            return new Elements<int>();
        }

        if (elementType == typeof(long))
        {
            return new Elements<long>();
        }

        if (elementType == typeof(Guid))
        {
            return new Elements<Guid>();
        }

        if (elementType == typeof(decimal))
        {
            return new Elements<decimal>();
        }

        if (elementType == typeof(DateTime))
        {
            return new Elements<DateTime>();
        }

        if (elementType == typeof(bool))
        {
            return new Elements<bool>();
        }

        if (elementType == typeof(double))
        {
            return new Elements<double>();
        }

        if (elementType == typeof(int?))
        {
            return new Elements<int?>();
        }

        return MakeValue(elementType);
    }

    [UnconditionalSuppressMessage(
        "AotAnalysis",
        "IL3050",
        Justification = "Element types are entity, anonymous or DTO types from the user's query (reference types, whose shared canonical code always exists).")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "MakeReferenceElements<T> is referenced statically and only creates collections.")]
    private static Elements MakeReference(Type elementType)
        => (Elements)typeof(CollectionFactory).GetMethod(nameof(MakeReferenceElements), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(elementType)
            .Invoke(null, null)!;

    [UnconditionalSuppressMessage(
        "AotAnalysis",
        "IL3050",
        Justification = "Element types are entity, anonymous or DTO types from the user's query (reference types, whose shared canonical code always exists) or common primitives handled above.")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "MakeElements<T> is referenced statically and only creates collections.")]
    private static Elements MakeValue(Type elementType)
        => (Elements)typeof(CollectionFactory).GetMethod(nameof(MakeElements), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(elementType)
            .Invoke(null, null)!;

    private static Elements MakeElements<T>() => new Elements<T>();

    private static Elements MakeReferenceElements<T>()
        where T : class
        => new ReferenceElements<T>();
}
