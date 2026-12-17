using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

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

    /// <summary>
    /// Creates the collection of a collection projection (one kind) and adds elements to it. An array projection
    /// (<paramref name="array"/>) is filled as a list and converted with <see cref="ToArray"/> once it is complete.
    /// </summary>
    internal sealed class Accessor(Elements elements, Kind kind, bool array = false)
    {
        /// <summary>Whether the projected collection is an array, built from the list by <see cref="ToArray"/>.</summary>
        public bool IsArray { get; } = array;

        public object Create() => elements.Create(kind);

        public void Add(object collection, object? item) => elements.Add(collection, item);

        /// <summary>The elements of a complete list created by <see cref="Create"/>, as an array.</summary>
        public object ToArray(object list) => elements.ToArray(list);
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

        /// <summary>The elements of a <see cref="List{T}"/> of this element type, as an array.</summary>
        public abstract object ToArray(object list);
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

        public override object ToArray(object list) => ((List<T>)list).ToArray();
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

    /// <summary>
    /// Common value types, compiled in with direct generic instantiations (and their <see cref="Nullable{T}"/> forms), so
    /// NativeAOT has their collection code even for query expressions the generator never sees (built at run time). The
    /// generator registers every other value type (enums, user structs). Keep in sync with the generator's
    /// <c>CollectionElementExtractor.IsCompiledIn</c>.
    /// </summary>
    private static readonly FrozenDictionary<Type, Elements> CompiledIn = CreateCompiledIn();

    private static readonly ConcurrentDictionary<Type, Elements> Cache = new(CompiledIn);

    /// <summary>
    /// An accessor for a projected collection of <paramref name="collectionType"/> (a list type, a set type, an
    /// interface they implement, or a one-dimensional array) with elements of <paramref name="elementType"/>.
    /// </summary>
    public static Accessor For(Type collectionType, Type elementType)
    {
        if (collectionType.IsSZArray && collectionType.GetElementType() == elementType)
        {
            // The array's code is the element type's List<T>.ToArray: compiled in, registered by the generator (G-2), or
            // shared canonical code for reference types, as for lists.
            return new Accessor(ForElement(elementType), Kind.List, array: true);
        }

        if (collectionType.IsArray || KindOf(collectionType) is not { } kind)
        {
            throw new InvalidOperationException($"EF Micro: collections of type '{collectionType.Name}' are not supported; use List<T>, HashSet<T> or T[].");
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

    /// <summary>Whether collections of <paramref name="elementType"/> are compiled in (see <see cref="CompiledIn"/>).</summary>
    public static bool IsCompiledIn(Type elementType) => CompiledIn.ContainsKey(elementType);

    private static FrozenDictionary<Type, Elements> CreateCompiledIn()
    {
        var types = new Dictionary<Type, Elements>();
        Add<bool>(types);
        Add<byte>(types);
        Add<short>(types);
        Add<int>(types);
        Add<long>(types);
        Add<float>(types);
        Add<double>(types);
        Add<decimal>(types);
        Add<Guid>(types);
        Add<DateTime>(types);
        Add<DateTimeOffset>(types);
        Add<DateOnly>(types);
        Add<TimeOnly>(types);
        Add<TimeSpan>(types);
        Add<char>(types);
        return types.ToFrozenDictionary();

        static void Add<T>(Dictionary<Type, Elements> types)
            where T : struct
        {
            types[typeof(T)] = new Elements<T>();
            types[typeof(T?)] = new Elements<T?>();
        }
    }

    /// <summary>Registers the operations for a value type the generator found in query expressions (G-2).</summary>
    public static void Register<T>()
    {
        if (typeof(T).IsValueType)
        {
            Cache.TryAdd(typeof(T), new Elements<T>());
        }
    }

    private static Elements Create(Type elementType)
    {
        if (elementType == typeof(string))
        {
            // A static reference-type instantiation: NativeAOT compiles the shared code MakeReference runs for every
            // other reference type.
            return MakeReferenceElements<string>();
        }

        if (!elementType.IsValueType)
        {
            return MakeReference(elementType);
        }

        // Common value types are compiled in (CompiledIn, already in the cache); the generator registers the other value
        // types it saw in query expressions at startup (RegisterCollectionElement<T>).
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            return MakeValue(elementType);
        }

        var name = Metadata.Building.ModelFinalizer.TypeName(elementType);
        throw new NotSupportedException(
            $"EF Micro: cannot create a collection of '{name}' under NativeAOT. The source generator registers the value types that query expressions project into collections, "
            + "and it did not see this one (for example in a query expression built at run time). Project the elements into a class (for example 'new { Value = ... }'), "
            + $"or call GeneratedCodeRegistry.RegisterCollectionElement<{name}>() at startup.");
    }

    [UnconditionalSuppressMessage(
        "AotAnalysis",
        "IL3050",
        Justification = "Reference type arguments only: NativeAOT runs them on shared canonical code, which the static string instantiation in Create roots.")]
    private static Elements MakeReference(Type elementType)
        => (Elements)typeof(CollectionFactory).GetMethod(nameof(MakeReferenceElements), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(elementType)
            .Invoke(null, null)!;

    [RequiresDynamicCode("Creates generic collection code for a value type at run time.")]
    private static Elements MakeValue(Type elementType)
        => (Elements)typeof(CollectionFactory).GetMethod(nameof(MakeElements), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(elementType)
            .Invoke(null, null)!;

    private static Elements MakeElements<T>() => new Elements<T>();

    private static Elements MakeReferenceElements<T>()
        where T : class
        => new ReferenceElements<T>();
}
