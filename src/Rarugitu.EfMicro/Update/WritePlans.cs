using System.Collections;
using System.Collections.Concurrent;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// The cached write commands of one entity type. SQL is rendered once per shape (all values are parameters) and shared
/// by every context instance of the context type; plans are immutable once published. Races while publishing only
/// build an equivalent plan twice.
/// </summary>
internal sealed class EntityWritePlans(IEntityType entityType)
{
    private WriteFilterHolder? _filter;

    public IEntityType EntityType { get; } = entityType;

    public InsertPlan? Insert { get; set; }

    /// <summary>Batched INSERT commands by number of rows (WRT-2).</summary>
    public ConcurrentDictionary<int, GeneratedSql> InsertBatches { get; } = new();

    public KeyedWritePlan? Update { get; set; }

    public KeyedWritePlan? Delete { get; set; }

    /// <summary>Partial updates (WRT-9) by the selected column indexes.</summary>
    public ConcurrentDictionary<string, KeyedWritePlan> PartialUpdates { get; } = new(StringComparer.Ordinal);

    /// <summary>The write-applied query filter (FLT-5), translated on first use.</summary>
    public WriteFilter? GetFilter(IWriteFilterTranslator translator, MicroContext context)
    {
        var holder = _filter;
        if (holder is null)
        {
            // Qualified with the table's name: unqualified, a column inside a subquery of the filter would be the
            // subquery's own column of that name, and the filter would not test the written row.
            holder = new WriteFilterHolder(translator.Translate(EntityType, EntityType.TableName, context));
            _filter = holder;
        }

        return holder.Filter;
    }

    private sealed record WriteFilterHolder(WriteFilter? Filter);
}

/// <summary>A cached single-row INSERT for one entity type (WRT-1), plus what is needed to render batches (WRT-2).</summary>
internal sealed class InsertPlan(
    GeneratedSql sql,
    string parameterPrefix,
    TableExpression table,
    IReadOnlyList<IProperty> values,
    IReadOnlyList<ColumnExpression> valueColumns,
    IReadOnlyList<IProperty> returning,
    IReadOnlyList<ColumnExpression> returningColumns,
    IReadOnlyList<ColumnExpression> keyColumns,
    bool hasTriggers)
{
    public GeneratedSql Sql { get; } = sql;

    public string ParameterPrefix { get; } = parameterPrefix;

    public TableExpression Table { get; } = table;

    /// <summary>The properties sent as parameters, in parameter order (<c>p0</c>, <c>p1</c>, ...).</summary>
    public IReadOnlyList<IProperty> Values { get; } = values;

    public IReadOnlyList<ColumnExpression> ValueColumns { get; } = valueColumns;

    /// <summary>The store-generated properties read back, in result column order.</summary>
    public IReadOnlyList<IProperty> Returning { get; } = returning;

    public IReadOnlyList<ColumnExpression> ReturningColumns { get; } = returningColumns;

    public IReadOnlyList<ColumnExpression> KeyColumns { get; } = keyColumns;

    public bool HasTriggers { get; } = hasTriggers;

    /// <summary>Whether some property gets a client-generated value (a version 7 Guid, MAP-10).</summary>
    public bool HasClientGeneratedValues { get; } = values.Any(v => v.IsClientGenerated);

    /// <summary>Whether a value converter runs on what the insert reads back: it can throw after the insert succeeded.</summary>
    public bool ReadsConvertedValues { get; } = returning.Any(p => p.TypeMapping.Converter is not null);

    /// <summary>
    /// Whether each INSERT without read-back is followed by a <c>SELECT</c> of its row count (SQL Server), read instead of
    /// the ADO.NET rows-affected value (W-13).
    /// </summary>
    public bool SelectsRowCount { get; init; }

    /// <summary>Whether the generated values are read back with a second statement, so the insert needs a transaction (WRT-7).</summary>
    public bool ReadsBackSeparately { get; init; }
}

/// <summary>A parameter whose value is read from the entity.</summary>
internal readonly record struct EntityParameter(string Name, IProperty Property, bool IsNullable);

/// <summary>A cached UPDATE or DELETE by key (WRT-3, WRT-4, WRT-9) with concurrency token (CON-*) and write filters (FLT-5).</summary>
internal sealed class KeyedWritePlan
{
    private readonly SqlCommandExpression _command;
    private readonly DatabaseProvider _provider;
    private readonly string[] _collections;
    private readonly (GeneratedSql Command, GeneratedSql Filter)? _sql;

    public KeyedWritePlan(SqlCommandExpression command, DatabaseProvider provider, IReadOnlyList<EntityParameter> entityParameters)
    {
        _command = command;
        _provider = provider;
        EntityParameters = entityParameters;
        _collections = CollectionFinder.Find(command);
        if (_collections.Length == 0 || !provider.CreateQuerySqlGenerator().RequiresCollectionValues)
        {
            _sql = WithFilterParameters(command is UpdateCommand update
                ? provider.UpdateSqlGenerator.Generate(update)
                : provider.UpdateSqlGenerator.Generate((DeleteCommand)command));
        }
    }

    public required string Operation { get; init; }

    public required string ParameterPrefix { get; init; }

    /// <summary>Parameters read from the entity: written columns, version counter, key and token.</summary>
    public IReadOnlyList<EntityParameter> EntityParameters { get; }

    /// <summary>The SQL of a plan that does not depend on the values of a write filter's collections.</summary>
    public GeneratedSql Sql => GetSql(null).Command;

    /// <summary>
    /// The command, and its parameters that come from the write filter. The SQL is fixed per plan unless the filter holds
    /// a collection whose rendering depends on its values (SQL Server <c>IN</c> lists, QRY-9): then it is rendered for each
    /// execution, as for <c>ExecuteUpdate</c> and <c>ExecuteDelete</c>.
    /// </summary>
    public (GeneratedSql Command, GeneratedSql Filter) GetSql(IReadOnlyDictionary<string, object?>? filterValues)
        => _sql ?? WithFilterParameters(_provider.UpdateSqlGenerator.Generate(_command, filterValues ?? throw new InvalidOperationException("The SQL depends on the values of the write filter.")));

    /// <summary>Reads each collection once: the SQL and its parameters must agree, and a lazy sequence may not repeat.</summary>
    public void CopyCollections(IDictionary<string, object?> filterValues)
    {
        foreach (var name in _collections)
        {
            if (filterValues.TryGetValue(name, out var value) && value is IEnumerable sequence)
            {
                filterValues[name] = sequence.Cast<object?>().ToList();
            }
        }
    }

    public required WriteFilter? Filter { get; init; }

    /// <summary>Store-generated values read back after an update (computed columns, row version).</summary>
    public required IReadOnlyList<IProperty> Returning { get; init; }

    /// <summary>Whether a value converter runs on what the update reads back: it can throw after the update succeeded.</summary>
    public required bool ReadsConvertedValues { get; init; }

    /// <summary>The version counter incremented on the entity after a successful update (CON-2).</summary>
    public required IProperty? VersionCounter { get; init; }

    /// <summary>Whether the command selects its own row count (SQL Server tables with triggers, WRT-7).</summary>
    public required bool SelectsRowCount { get; init; }

    /// <summary>Whether the generated values are read back with a second statement, so the update needs a transaction (WRT-7).</summary>
    public required bool ReadsBackSeparately { get; init; }

    private (GeneratedSql Command, GeneratedSql Filter) WithFilterParameters(GeneratedSql sql)
    {
        var entityParameters = EntityParameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var filterParameters = sql.Parameters.Where(p => !entityParameters.Contains(p.Name)).ToArray();
        return (sql, new GeneratedSql(string.Empty, filterParameters) { CollectionParameters = sql.CollectionParameters });
    }

    private sealed class CollectionFinder : SqlExpressionVisitor
    {
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        public static string[] Find(SqlExpression expression)
        {
            var finder = new CollectionFinder();
            finder.Visit(expression);
            return [.. finder._names];
        }

        protected internal override SqlExpression VisitIn(InExpression node)
        {
            if (node.ValuesParameter is { } parameter)
            {
                _names.Add(parameter.Name);
            }

            return base.VisitIn(node);
        }
    }
}
