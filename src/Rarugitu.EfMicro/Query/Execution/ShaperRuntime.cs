using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>A collection loaded with a query: a collection projection (QRY-3) or a collection Include (REL-3).</summary>
internal sealed class CollectionNode
{
    public required int Index { get; init; }

    /// <summary>The statement whose rows fill this collection (0 for single query; one per collection with AsSplitQuery).</summary>
    public required int Statement { get; init; }

    /// <summary>Ordinals of the parent's row identifier in the statement where the parent is shaped.</summary>
    public required int[] RegisterKeyOrdinals { get; init; }

    /// <summary>Ordinals of the parent's row identifier in this collection's statement.</summary>
    public required int[] LookupKeyOrdinals { get; init; }

    /// <summary>Ordinals of the element's identifier (collection projections; Include elements dedupe by identity).</summary>
    public required int[] ChildKeyOrdinals { get; init; }

    /// <summary>
    /// Collection projections in a single query: the ordinal of a value that is NULL only when the row has no element
    /// (the collection's LEFT JOIN / OUTER APPLY found nothing), as the identifier itself may contain NULLs; -1 when
    /// every row has an element (split queries).
    /// </summary>
    public int MarkerOrdinal { get; init; } = -1;

    public Func<ShaperContext, DbDataReader, object?> Element { get; set; } = null!;

    /// <summary>The included navigation, or <see langword="null"/> for a collection projection.</summary>
    public INavigation? Navigation { get; init; }

    /// <summary>Creates and fills the collection object of a projection.</summary>
    public CollectionFactory.Accessor? Collection { get; init; }
}

/// <summary>The elements collected so far for one parent.</summary>
internal sealed class CollectionState(object collection, CollectionFactory.Accessor accessor, object? owner)
{
    private HashSet<object>? _seen;

    public object Collection { get; } = collection;

    public object? Owner { get; } = owner;

    /// <summary>Adds a projected element once per element identifier.</summary>
    public bool TryAdd(object key, Func<object?> element)
    {
        _seen ??= new HashSet<object>(KeyComparer.Instance);
        if (!_seen.Add(key))
        {
            return false;
        }

        accessor.Add(Collection, element());
        return true;
    }

    /// <summary>Adds an entity once (identity resolution makes the same row the same instance).</summary>
    public bool TryAddEntity(object entity)
    {
        _seen ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (!_seen.Add(entity))
        {
            return false;
        }

        accessor.Add(Collection, entity);
        return true;
    }

    public void MarkPresent(IEnumerable<object> existing)
    {
        _seen ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var item in existing)
        {
            _seen.Add(item);
        }
    }
}

/// <summary>
/// Per-execution shaping state: the identity map (REL-4), the collections being filled, and the parameter values.
/// Never shared between executions, so no instance is shared between two queries.
/// </summary>
internal sealed class ShaperContext
{
    private Dictionary<IEntityType, Dictionary<object, object>>? _identityMaps;
    private Dictionary<(object Owner, INavigation Navigation), CollectionState>? _navigationStates;

    public ShaperContext(QueryContext queryContext, int nodeCount)
    {
        QueryContext = queryContext;
        if (nodeCount == 0)
        {
            NodeStates = [];
            return;
        }

        NodeStates = new Dictionary<object, CollectionState>[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            NodeStates[i] = new Dictionary<object, CollectionState>(KeyComparer.Instance);
        }
    }

    public QueryContext QueryContext { get; }

    public CollectionNode[] Nodes { get; set; } = [];

    /// <summary>Per collection node: the state of each parent, keyed by the parent's row identifier.</summary>
    public Dictionary<object, CollectionState>[] NodeStates { get; }

    public void ClearNodeStates()
    {
        foreach (var states in NodeStates)
        {
            states.Clear();
        }
    }

    public bool TryGetIdentity(IEntityType entityType, object key, [NotNullWhen(true)] out object? entity)
    {
        entity = null;
        return _identityMaps is not null && _identityMaps.TryGetValue(entityType, out var map) && map.TryGetValue(key, out entity);
    }

    public void AddIdentity(IEntityType entityType, object key, object entity)
    {
        _identityMaps ??= new Dictionary<IEntityType, Dictionary<object, object>>(ReferenceEqualityComparer.Instance);
        if (!_identityMaps.TryGetValue(entityType, out var map))
        {
            map = new Dictionary<object, object>(KeyComparer.Instance);
            _identityMaps[entityType] = map;
        }

        map[key] = entity;
    }

    /// <summary>The state of an entity's collection navigation (created, and assigned to the entity, on first use).</summary>
    public CollectionState GetNavigationState(object owner, INavigation navigation)
    {
        _navigationStates ??= new Dictionary<(object Owner, INavigation Navigation), CollectionState>(OwnerNavigationComparer.Instance);
        if (!_navigationStates.TryGetValue((owner, navigation), out var state))
        {
            var accessor = CollectionFactory.For(navigation.ClrType, navigation.TargetEntityType.ClrType);
            var collection = navigation.Accessor.GetValue(owner);
            if (collection is null)
            {
                collection = accessor.Create();
                navigation.Accessor.SetValue(owner, collection);
            }

            state = new CollectionState(collection, accessor, owner);
            if (collection is System.Collections.IEnumerable existing)
            {
                state.MarkPresent(existing.Cast<object>());
            }

            _navigationStates[(owner, navigation)] = state;
        }

        return state;
    }

    private sealed class OwnerNavigationComparer : IEqualityComparer<(object Owner, INavigation Navigation)>
    {
        public static readonly OwnerNavigationComparer Instance = new();

        public bool Equals((object Owner, INavigation Navigation) x, (object Owner, INavigation Navigation) y)
            => ReferenceEquals(x.Owner, y.Owner) && ReferenceEquals(x.Navigation, y.Navigation);

        public int GetHashCode((object Owner, INavigation Navigation) obj)
            => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Owner), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Navigation));
    }
}

/// <summary>Static helpers called by compiled shapers (found with <c>typeof(ShaperRuntime).GetMethod</c>, so trim-safe).</summary>
internal static class ShaperRuntime
{
    public static readonly MethodInfo EntityMethod = typeof(ShaperRuntime).GetMethod(nameof(Entity))!;
    public static readonly MethodInfo ComplexMethod = typeof(ShaperRuntime).GetMethod(nameof(Complex))!;
    public static readonly MethodInfo ReadMethod = typeof(ShaperRuntime).GetMethod(nameof(Read))!;
    public static readonly MethodInfo ReadNotNullMethod = typeof(ShaperRuntime).GetMethod(nameof(ReadNotNull))!;
    public static readonly MethodInfo StartCollectionMethod = typeof(ShaperRuntime).GetMethod(nameof(StartCollection))!;
    public static readonly MethodInfo ParameterMethod = typeof(ShaperRuntime).GetMethod(nameof(Parameter))!;
    public static readonly MethodInfo NullResultMethod = typeof(ShaperRuntime).GetMethod(nameof(NullResult))!;
    public static readonly MethodInfo IsDBNullMethod = typeof(DbDataReader).GetMethod(nameof(DbDataReader.IsDBNull), [typeof(int)])!;

    /// <summary>The typed <see cref="DbDataReader"/> getters, by the CLR type they return.</summary>
    private static readonly Dictionary<Type, MethodInfo> TypedGetters = new()
    {
        [typeof(int)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetInt32), [typeof(int)])!,
        [typeof(long)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetInt64), [typeof(int)])!,
        [typeof(short)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetInt16), [typeof(int)])!,
        [typeof(byte)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetByte), [typeof(int)])!,
        [typeof(bool)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetBoolean), [typeof(int)])!,
        [typeof(decimal)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetDecimal), [typeof(int)])!,
        [typeof(double)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetDouble), [typeof(int)])!,
        [typeof(float)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetFloat), [typeof(int)])!,
        [typeof(string)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetString), [typeof(int)])!,
        [typeof(Guid)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetGuid), [typeof(int)])!,
        [typeof(DateTime)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetDateTime), [typeof(int)])!,
    };

    /// <summary>
    /// The typed getter that reads <paramref name="mapping"/>'s values exactly as <see cref="TypeMapping.ReadProviderValue"/>
    /// does, when its result converts to <paramref name="targetType"/> without a converter call (no converter, or the default
    /// enum conversion); otherwise <see langword="null"/>.
    /// </summary>
    public static MethodInfo? TypedGetter(TypeMapping mapping, Type targetType)
    {
        if (!mapping.HasTypedRead)
        {
            return null;
        }

        var model = mapping.Converter switch
        {
            null => mapping.ProviderClrType,
            Metadata.Conventions.RuntimeConverters.EnumToUnderlyingConverter converter
                when converter.ModelClrType.IsEnum && Enum.GetUnderlyingType(converter.ModelClrType) == mapping.ProviderClrType => converter.ModelClrType,
            _ => null,
        };
        return model == targetType && TypedGetters.TryGetValue(mapping.ProviderClrType, out var getter) ? getter : null;
    }

    /// <summary>The error for a NULL read into a non-nullable result (see <see cref="ReadNotNull"/>).</summary>
    public static Exception NullResult(string description, Type targetType)
        => new InvalidOperationException(
            $"EF Micro: the query returned NULL for {description} of the non-nullable type '{targetType.Name}'. "
            + "Cast the value to a nullable type in the projection (e.g. (int?)x.Value) or filter out the rows without a value.");

    /// <summary>Shapes an entity with identity resolution (REL-4) and its included navigations (REL-3).</summary>
    public static object? Entity(ShaperContext context, DbDataReader reader, EntityShaperInfo info)
    {
        object? entity;
        object? key = null;
        if (info.KeyOrdinals.Length > 0 && info.ResolveIdentity)
        {
            key = KeyReader.Read(reader, info.KeyOrdinals);
            if (key is null)
            {
                if (info.IsNullable)
                {
                    return null;
                }

                throw new InvalidOperationException($"EF Micro: a row of '{info.EntityType.DisplayName}' has a NULL key.");
            }

            if (context.TryGetIdentity(info.EntityType, key, out entity))
            {
                ShapeIncludes(context, reader, info, entity);
                return entity;
            }
        }

        entity = info.Materializer.Materialize(reader);
        if (entity is null)
        {
            return null;
        }

        if (key is not null)
        {
            context.AddIdentity(info.EntityType, key, entity);
        }

        ShapeIncludes(context, reader, info, entity);
        return entity;
    }

    private static void ShapeIncludes(ShaperContext context, DbDataReader reader, EntityShaperInfo info, object entity)
    {
        foreach (var (navigation, target) in info.References)
        {
            var related = Entity(context, reader, target);
            if (related is null)
            {
                continue;
            }

            navigation.Accessor.SetValue(entity, related);
            FixupInverse(context, navigation, entity, related);
        }

        foreach (var (navigation, nodeIndex) in info.Collections)
        {
            var node = context.Nodes[nodeIndex];
            context.NodeStates[nodeIndex][KeyReader.ReadIdentifier(reader, node.RegisterKeyOrdinals)] = context.GetNavigationState(entity, navigation);
        }
    }

    /// <summary>Connects the inverse navigation of a loaded relationship (REL-3).</summary>
    internal static void FixupInverse(ShaperContext context, INavigation navigation, object owner, object related)
    {
        if (navigation.Inverse is not { } inverse)
        {
            return;
        }

        if (inverse.IsCollection)
        {
            context.GetNavigationState(related, inverse).TryAddEntity(owner);
        }
        else if (inverse.Accessor.CanSet)
        {
            inverse.Accessor.SetValue(related, owner);
        }
    }

    public static object? Complex(DbDataReader reader, EntityMaterializer materializer) => materializer.Materialize(reader);

    /// <summary>Reads a value converted to the model type (null for NULL).</summary>
    public static object? Read(DbDataReader reader, int ordinal, TypeMapping mapping, Type targetType)
    {
        var value = mapping.ReadValue(reader, ordinal);
        return value is null ? null : Coerce(value, targetType);
    }

    /// <summary>Reads a value for a non-nullable result, with a clear error for NULL.</summary>
    public static object ReadNotNull(DbDataReader reader, int ordinal, TypeMapping mapping, Type targetType, string description)
    {
        var value = mapping.ReadValue(reader, ordinal);
        if (value is null)
        {
            throw NullResult(description, targetType);
        }

        return Coerce(value, targetType);
    }

    /// <summary>Converts between numeric representations the database may return (e.g. bigint for int aggregates).</summary>
    private static object Coerce(object value, Type targetType)
    {
        if (targetType.IsInstanceOfType(value) || targetType == typeof(object))
        {
            return value;
        }

        if (targetType.IsEnum)
        {
            return Enum.ToObject(targetType, value);
        }

        if (value is IConvertible && (targetType.IsPrimitive || targetType == typeof(decimal)))
        {
            return Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
        }

        return value;
    }

    /// <summary>Starts a projected collection for the element being shaped and registers it for the following rows.</summary>
    public static object StartCollection(ShaperContext context, DbDataReader reader, int nodeIndex)
    {
        var node = context.Nodes[nodeIndex];
        var collection = node.Collection!.Create();
        context.NodeStates[nodeIndex][KeyReader.ReadIdentifier(reader, node.RegisterKeyOrdinals)] = new CollectionState(collection, node.Collection, owner: null);

        return collection;
    }

    public static object? Parameter(ShaperContext context, string name) => context.QueryContext.ParameterValues.GetValueOrDefault(name);

    /// <summary>Adds the elements of the current row to the collections they belong to.</summary>
    public static void ProcessCollections(ShaperContext context, DbDataReader reader, int statement)
    {
        foreach (var node in context.Nodes)
        {
            if (node.Statement != statement)
            {
                continue;
            }

            if (!context.NodeStates[node.Index].TryGetValue(KeyReader.ReadIdentifier(reader, node.LookupKeyOrdinals), out var state))
            {
                continue;
            }

            if (node.Navigation is { } navigation)
            {
                if (node.Element(context, reader) is { } element && state.TryAddEntity(element))
                {
                    FixupInverse(context, navigation.Inverse is null ? navigation : navigation, state.Owner!, element);
                }
            }
            else if (node.MarkerOrdinal < 0 || !reader.IsDBNull(node.MarkerOrdinal))
            {
                state.TryAdd(KeyReader.ReadIdentifier(reader, node.ChildKeyOrdinals), () => node.Element(context, reader));
            }
        }
    }
}

/// <summary>Creates the collection objects of collection projections and navigations.</summary>
internal static class CollectionFactory
{
    /// <summary>Creates a collection and adds elements to it.</summary>
    internal sealed class Accessor(Func<object> create, Action<object, object?> add)
    {
        public Func<object> Create { get; } = create;

        public Action<object, object?> Add { get; } = add;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, bool), Accessor> Cache = new();

    /// <summary>
    /// An accessor for <paramref name="collectionType"/> (a list type, a set type, or an interface they implement) with
    /// elements of <paramref name="elementType"/>.
    /// </summary>
    public static Accessor For(Type collectionType, Type elementType)
    {
        var set = collectionType.IsGenericType && collectionType.GetGenericTypeDefinition() is var definition
                  && (definition == typeof(HashSet<>) || definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>));
        if (collectionType.IsArray)
        {
            throw new InvalidOperationException($"EF Micro: collections of type '{collectionType.Name}' are not supported; use List<T> or HashSet<T>.");
        }

        return Cache.GetOrAdd((elementType, set), static key => Create(key.Item1, key.Item2));
    }

    private static Accessor Create(Type elementType, bool set)
    {
        if (elementType == typeof(int))
        {
            return Make<int>(set);
        }

        if (elementType == typeof(long))
        {
            return Make<long>(set);
        }

        if (elementType == typeof(string))
        {
            return Make<string>(set);
        }

        if (elementType == typeof(Guid))
        {
            return Make<Guid>(set);
        }

        if (elementType == typeof(decimal))
        {
            return Make<decimal>(set);
        }

        if (elementType == typeof(DateTime))
        {
            return Make<DateTime>(set);
        }

        if (elementType == typeof(bool))
        {
            return Make<bool>(set);
        }

        if (elementType == typeof(double))
        {
            return Make<double>(set);
        }

        if (elementType == typeof(int?))
        {
            return Make<int?>(set);
        }

        return MakeReflective(elementType, set);
    }

    [UnconditionalSuppressMessage(
        "AotAnalysis",
        "IL3050",
        Justification = "Element types are entity, anonymous or DTO types from the user's query (reference types, whose shared canonical code always exists) or common primitives handled above.")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Make<T> is referenced statically and only creates List<T>/HashSet<T>.")]
    private static Accessor MakeReflective(Type elementType, bool set)
        => (Accessor)typeof(CollectionFactory).GetMethod(nameof(Make), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(elementType)
            .Invoke(null, [set])!;

    private static Accessor Make<T>(bool set)
        => set
            ? new Accessor(static () => new HashSet<T>(), static (c, v) => ((ICollection<T>)c).Add((T)v!))
            : new Accessor(static () => new List<T>(), static (c, v) => ((ICollection<T>)c).Add((T)v!));
}
