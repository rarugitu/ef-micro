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

    /// <summary>
    /// The client code of the element projection when it reads collections of its own (QRY-8): <see cref="Element"/> then
    /// returns the values read from the element's row, and this builds the element once the result is complete.
    /// </summary>
    public Func<ShaperContext, object?[], object?>? Finish { get; set; }

    /// <summary>The included navigation, or <see langword="null"/> for a collection projection.</summary>
    public INavigation? Navigation { get; init; }

    /// <summary>Creates and fills the collection object of a projection.</summary>
    public CollectionFactory.Accessor? Collection { get; init; }
}

/// <summary>The elements collected so far for one parent: a collection projection or a collection navigation.</summary>
internal abstract class CollectionState(object? owner)
{
    /// <summary>The entity whose collection navigation this is, or <see langword="null"/> for a projection.</summary>
    public object? Owner { get; } = owner;

    /// <summary>Adds a projected element once per element identifier (collection projections).</summary>
    public virtual bool TryAdd(object key, Func<object?> element) => throw new InvalidOperationException("EF Micro: internal error: a navigation collection received a projected element.");

    /// <summary>Adds an entity once (collection navigations; identity resolution makes the same row the same instance).</summary>
    public virtual bool TryAddEntity(object entity) => throw new InvalidOperationException("EF Micro: internal error: a projected collection received an included entity.");
}

/// <summary>The collection of a collection projection (QRY-3).</summary>
internal sealed class ProjectionCollectionState(object collection, CollectionFactory.Accessor accessor, bool deferred) : CollectionState(null)
{
    private HashSet<object>? _seen;
    private List<object?>? _pending;

    public object Collection { get; } = collection;

    /// <summary>
    /// Adds a projected element once per element identifier. When the element's client code is deferred
    /// (<see cref="CollectionNode.Finish"/>), the values read from its row are kept until <see cref="Finish"/>.
    /// </summary>
    public override bool TryAdd(object key, Func<object?> element)
    {
        _seen ??= new HashSet<object>(KeyComparer.Instance);
        if (!_seen.Add(key))
        {
            return false;
        }

        if (deferred)
        {
            (_pending ??= []).Add(element());
        }
        else
        {
            accessor.Add(Collection, element());
        }

        return true;
    }

    /// <summary>Builds the deferred elements, in row order, and adds them to the collection.</summary>
    public void Finish(ShaperContext context, Func<ShaperContext, object?[], object?> finish)
    {
        if (_pending is not { } pending)
        {
            return;
        }

        _pending = null;
        foreach (var values in pending)
        {
            accessor.Add(Collection, finish(context, (object?[])values!));
        }
    }
}

/// <summary>
/// The collection navigation of one entity during fix-up (REL-3), for every shape the model accepts (M-2): entities are
/// added to the existing collection when it can be added to; otherwise the collection is replaced by one of the declared
/// shape holding the existing items and the new ones, through the setter or the backing field. Arrays are written when
/// the result is complete (<see cref="ShaperContext.CompleteCollections"/>), so a result's rows do not copy them.
/// </summary>
internal sealed class NavigationCollectionState : CollectionState
{
    private readonly ShaperContext _context;
    private readonly Internal.NavigationCollectionAccessor _accessor;
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private object? _collection;
    private List<object>? _pending;

    public NavigationCollectionState(ShaperContext context, object owner, Internal.NavigationCollectionAccessor accessor)
        : base(owner)
    {
        _context = context;
        _accessor = accessor;
        var existing = accessor.Get(owner);
        if (existing is null)
        {
            // Included collections are loaded even when empty: an empty collection, not null.
            if (accessor.CreatesArray)
            {
                StartPending([]);
            }
            else
            {
                accessor.EnsureCanSet(null);
                _collection = accessor.Create([]);
                accessor.Set(owner, _collection);
            }

            return;
        }

        foreach (var item in (System.Collections.IEnumerable)existing)
        {
            _seen.Add(item);
        }

        _collection = existing;
    }

    public override bool TryAddEntity(object entity)
    {
        if (!_seen.Add(entity))
        {
            return false;
        }

        if (_pending is not null)
        {
            _pending.Add(entity);
            return true;
        }

        if (_accessor.TryAdd(_collection!, entity))
        {
            return true;
        }

        // An array or a read-only collection: replace it with one holding its items and the new entity.
        List<object> items = [.. ((System.Collections.IEnumerable)_collection!).Cast<object>(), entity];
        if (_accessor.CreatesArray)
        {
            StartPending(items);
        }
        else
        {
            _accessor.EnsureCanSet(_collection);
            _collection = _accessor.Create(items);
            _accessor.Set(Owner!, _collection);
        }

        return true;
    }

    /// <summary>Writes the pending array.</summary>
    public void Flush()
    {
        if (_pending is not { } pending)
        {
            return;
        }

        _pending = null;
        _collection = _accessor.Create(pending);
        _accessor.Set(Owner!, _collection);
    }

    private void StartPending(List<object> items)
    {
        _accessor.EnsureCanSet(_collection);
        _collection = null;
        _pending = items;
        _context.AddPendingNavigation(this);
    }
}

/// <summary>
/// Per-execution shaping state: the identity map (REL-4), the collections being filled, and the parameter values.
/// Never shared between executions, so no instance is shared between two queries.
/// </summary>
internal sealed class ShaperContext
{
    private Dictionary<IEntityType, Dictionary<object, object>>? _identityMaps;
    private Dictionary<(object Owner, INavigation Navigation), NavigationCollectionState>? _navigationStates;
    private List<NavigationCollectionState>? _pendingNavigations;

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

    /// <summary>
    /// Completes the collections of the results read so far: writes pending navigation arrays (M-2), then runs the deferred
    /// client code of collection elements (QRY-8), deepest collections first (a nested collection's node comes after its
    /// parent's), so element code sees complete nested collections.
    /// </summary>
    public void CompleteCollections()
    {
        if (_pendingNavigations is { Count: > 0 } pending)
        {
            foreach (var state in pending)
            {
                state.Flush();
            }

            pending.Clear();
        }

        for (var i = Nodes.Length - 1; i >= 0; i--)
        {
            if (Nodes[i].Finish is not { } finish)
            {
                continue;
            }

            foreach (var state in NodeStates[i].Values)
            {
                ((ProjectionCollectionState)state).Finish(this, finish);
            }
        }
    }

    /// <summary>Registers a navigation whose new collection is written by <see cref="CompleteCollections"/>.</summary>
    public void AddPendingNavigation(NavigationCollectionState state) => (_pendingNavigations ??= []).Add(state);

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
        _navigationStates ??= new Dictionary<(object Owner, INavigation Navigation), NavigationCollectionState>(OwnerNavigationComparer.Instance);
        if (!_navigationStates.TryGetValue((owner, navigation), out var state))
        {
            state = new NavigationCollectionState(this, owner, Internal.NavigationCollectionAccessor.For(navigation));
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
    public static readonly MethodInfo NewValuesMethod = typeof(ShaperRuntime).GetMethod(nameof(NewValues))!;
    public static readonly MethodInfo ToArrayMethod = typeof(ShaperRuntime).GetMethod(nameof(ToArray))!;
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

    /// <summary>The array a deferred shaper reads the values of a row into (an expression cannot create arrays without dynamic code).</summary>
    public static object?[] NewValues(int count) => new object?[count];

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
    public static object? Read(DbDataReader reader, int ordinal, TypeMapping mapping, Type targetType, string description)
        => ReadConverted(reader, ordinal, mapping, targetType, description);

    /// <summary>Reads a value for a non-nullable result, with a clear error for NULL.</summary>
    public static object ReadNotNull(DbDataReader reader, int ordinal, TypeMapping mapping, Type targetType, string description)
        => ReadConverted(reader, ordinal, mapping, targetType, description) ?? throw NullResult(description, targetType);

    /// <summary>
    /// Reads a value through the mapping (and its converter) and converts it to the result type. Conversion failures (a
    /// text that is not an enum name or a stored boolean, an overflow, a value of an unexpected type) name the column or
    /// the projected member, as entity reads do (M-12); the value itself is left to the inner exception.
    /// </summary>
    private static object? ReadConverted(DbDataReader reader, int ordinal, TypeMapping mapping, Type targetType, string description)
    {
        try
        {
            var value = mapping.ReadValue(reader, ordinal);
            return value is null ? null : Coerce(value, targetType);
        }
        catch (Exception e) when (e is FormatException or OverflowException or InvalidCastException or ArgumentException)
        {
            throw ReadFailed(description, mapping, targetType, e);
        }
    }

    /// <summary>The error for a value of a scalar result that could not be read or converted (see <see cref="ReadConverted"/>).</summary>
    private static InvalidOperationException ReadFailed(string description, TypeMapping mapping, Type targetType, Exception exception)
        => new(
            $"EF Micro: the value of {description} could not be read as '{Metadata.Building.ModelFinalizer.TypeName(targetType)}' from the store type '{mapping.StoreType}'"
            + (mapping.Converter is not null ? " through its value converter" : string.Empty)
            + $" ({exception.GetType().Name}). See the inner exception.",
            exception);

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
        var state = new ProjectionCollectionState(collection, node.Collection, deferred: node.Finish is not null);
        context.NodeStates[nodeIndex][KeyReader.ReadIdentifier(reader, node.RegisterKeyOrdinals)] = state;

        return collection;
    }

    /// <summary>
    /// The array of a <c>ToArray()</c> collection projection: the elements of its list (<paramref name="list"/>, as
    /// <see cref="StartCollection"/> returned it), called by deferred client code once the result is complete (QRY-8).
    /// </summary>
    public static object ToArray(object list, CollectionFactory.Accessor accessor) => accessor.ToArray(list);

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
