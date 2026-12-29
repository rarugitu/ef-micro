using System.Collections.Concurrent;
using System.Data.Common;
using System.Text;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Query.Translation;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>Per-execution state: the context and the parameter values (extracted and computed).</summary>
internal sealed class QueryContext(MicroContext context, ParameterValues parameterValues)
{
    public MicroContext Context { get; } = context;

    public ParameterValues ParameterValues { get; } = parameterValues;
}

/// <summary>One SQL statement of a plan (a plan has several with AsSplitQuery).</summary>
internal sealed class StatementPlan
{
    private readonly ConcurrentDictionary<string, GeneratedSql> _byShape = new(StringComparer.Ordinal);
    private readonly GeneratedSql? _sql;
    private readonly DatabaseProvider _provider;
    private readonly SqlParameterExpression[] _collectionParameters;

    public StatementPlan(SelectExpression select, DatabaseProvider provider)
    {
        Select = select;
        Info = new Diagnostics.CommandInfo("SELECT", SingleTable(select));
        _provider = provider;
        _collectionParameters = CollectionParameterFinder.Find(select);
        var generator = provider.CreateQuerySqlGenerator();
        ParameterPrefix = generator.ParameterPrefix;
        if (_collectionParameters.Length == 0 || !generator.RequiresCollectionValues)
        {
            _sql = generator.Generate(select);
        }
    }

    public SelectExpression Select { get; }

    /// <summary>The names of the collection parameters of the statement (<c>IN</c> lists).</summary>
    public IEnumerable<string> CollectionParameters => _collectionParameters.Select(p => p.Name);

    /// <summary>
    /// The statement for diagnostics: <c>SELECT</c>, with the table as <c>db.collection.name</c> when the statement reads
    /// a single table (no joins or set operations; A-5).
    /// </summary>
    public Diagnostics.CommandInfo Info { get; }

    public string ParameterPrefix { get; }

    /// <summary>The <c>TagWith</c> comments rendered before the statement per execution (A-2), if any.</summary>
    public TagPrefix? Tags { get; init; }

    /// <summary>
    /// The SQL for an execution. It is fixed per plan unless the statement holds collection parameters whose rendering
    /// depends on the values (SQL Server IN lists, QRY-9); those texts are cached per padded size. <c>TagWith</c> texts
    /// are added per execution.
    /// </summary>
    public GeneratedSql GetSql(IReadOnlyDictionary<string, object?> values)
        => Tags is null ? GetStatementSql(values) : Tags.Apply(GetStatementSql(values), values);

    private GeneratedSql GetStatementSql(IReadOnlyDictionary<string, object?> values)
    {
        if (_sql is not null)
        {
            return _sql;
        }

        var generator = _provider.CreateQuerySqlGenerator();
        var key = generator.GetCollectionShapeKey(_collectionParameters, values, 0);
        if (key is null)
        {
            return generator.Generate(Select, values);
        }

        if (_byShape.TryGetValue(key, out var sql))
        {
            return sql;
        }

        sql = generator.Generate(Select, values);
        if (_byShape.Count < 64)
        {
            _byShape.TryAdd(key, sql);
        }

        return sql;
    }

    private static string? SingleTable(SelectExpression select)
        => select.Tables switch
        {
            [TableExpression table] => table.Name,
            [SelectExpression inner] => SingleTable(inner),
            _ => null,
        };

    /// <summary>Creates the ADO.NET command with this execution's parameter values.</summary>
    public DbCommand CreateCommand(ConnectionLease lease, QueryContext queryContext, int? commandTimeout)
    {
        var values = queryContext.ParameterValues;
        var sql = GetSql(values);
        var command = lease.CreateCommand(sql.CommandText, commandTimeout);
        AddParameters(command, sql, values, ParameterPrefix, _provider);
        return command;
    }

    internal static void AddParameters(DbCommand command, GeneratedSql sql, IReadOnlyDictionary<string, object?> values, string prefix, DatabaseProvider provider)
    {
        Dictionary<string, List<object?>>? collections = null;
        var parameters = sql.Parameters;
        var names = sql.PrefixedNames(prefix);
        for (var i = 0; i < names.Length; i++)
        {
            var parameter = parameters[i];
            var name = names[i];
            var mapping = parameter.TypeMapping ?? throw new InvalidOperationException($"EF Micro: the parameter '{parameter.Name}' has no type mapping.");
            if (sql.CollectionParameters is { } sources && sources.TryGetValue(parameter.Name, out var source))
            {
                collections ??= new Dictionary<string, List<object?>>(StringComparer.Ordinal);
                if (!collections.TryGetValue(source.CollectionName, out var items))
                {
                    items = NonNullItems(values.GetValueOrDefault(source.CollectionName));
                    collections[source.CollectionName] = items;
                }

                switch (source.Kind)
                {
                    case CollectionParameterKind.Element:
                        // Padding repeats the last value; the position is clamped at bind time (the SQL text is cached per padded size).
                        command.Parameters.Add(source.ElementMapping.CreateParameter(command, name, items[source.ValueIndex(items.Count)], nullable: false));
                        break;
                    case CollectionParameterKind.Json:
                        command.Parameters.Add(mapping.CreateParameter(command, name, ToJson(items, source.ElementMapping), nullable: false));
                        break;
                    default:
                        command.Parameters.Add(provider.CreateQuerySqlGenerator().CreateCollectionParameter(command, name, source, values.GetValueOrDefault(source.CollectionName)));
                        break;
                }

                continue;
            }

            if (!values.TryGetValue(parameter.Name, out var value))
            {
                throw new InvalidOperationException($"EF Micro: no value was extracted for the query parameter '{parameter.Name}'.");
            }

            command.Parameters.Add(mapping.CreateParameter(command, name, value, parameter.IsNullable));
        }
    }

    private static List<object?> NonNullItems(object? value)
    {
        var items = new List<object?>();
        if (value is System.Collections.IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (item is not null)
                {
                    items.Add(item);
                }
            }
        }

        return items;
    }

    /// <summary>
    /// A JSON array of provider values for OPENJSON (SQL Server lists too large for one parameter per element). Date and
    /// time values use culture-independent ISO 8601 formats with every fractional digit (Q-13): <c>2024-01-13</c>,
    /// <c>01:02:03.4560000</c>, <c>2024-01-13T01:02:03.4560000</c> (the wall-clock value, like a <c>datetime2</c> parameter),
    /// <c>2024-01-13T01:02:03.4560000+02:00</c>.
    /// </summary>
    internal static string ToJson(List<object?> items, TypeMapping elementMapping)
    {
        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var item in items)
            {
                switch (elementMapping.ToProviderValue(item))
                {
                    case null:
                        writer.WriteNullValue();
                        break;
                    case string s:
                        writer.WriteStringValue(s);
                        break;
                    case byte[] bytes:
                        // OPENJSON reads a binary column from base64.
                        writer.WriteBase64StringValue(bytes);
                        break;
                    case bool b:
                        writer.WriteBooleanValue(b);
                        break;
                    case int i:
                        writer.WriteNumberValue(i);
                        break;
                    case long l:
                        writer.WriteNumberValue(l);
                        break;
                    case short s16:
                        writer.WriteNumberValue(s16);
                        break;
                    case byte b8:
                        writer.WriteNumberValue(b8);
                        break;
                    case decimal d:
                        writer.WriteNumberValue(d);
                        break;
                    case double f:
                        writer.WriteNumberValue(f);
                        break;
                    case float f32:
                        writer.WriteNumberValue(f32);
                        break;
                    case Guid g:
                        writer.WriteStringValue(g);
                        break;
                    case DateTime dt:
                        writer.WriteStringValue(dt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case DateTimeOffset dto:
                        writer.WriteStringValue(dto.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case DateOnly date:
                        writer.WriteStringValue(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case TimeOnly time:
                        writer.WriteStringValue(time.ToString("HH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case TimeSpan span:
                        writer.WriteStringValue(span >= TimeSpan.Zero && span.Ticks < TimeSpan.TicksPerDay
                            ? span.ToString(@"hh\:mm\:ss\.fffffff", System.Globalization.CultureInfo.InvariantCulture)
                            : span.ToString("c", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case IFormattable formattable:
                        writer.WriteStringValue(formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case var other:
                        writer.WriteStringValue(other.ToString());
                        break;
                }
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

}

/// <summary>Finds the collection parameters (<c>IN</c> lists) of a statement or write command.</summary>
internal sealed class CollectionParameterFinder : SqlExpressionVisitor
{
    private readonly List<SqlParameterExpression> _found = [];

    public static SqlParameterExpression[] Find(SqlExpression expression)
    {
        var finder = new CollectionParameterFinder();
        finder.Visit(expression);
        return finder._found.DistinctBy(p => p.Name).ToArray();
    }

    protected internal override SqlExpression VisitIn(InExpression node)
    {
        if (node.ValuesParameter is { } parameter)
        {
            _found.Add(parameter);
        }

        return base.VisitIn(node);
    }
}

/// <summary>How the rows of a plan become results.</summary>
internal enum ShapingMode
{
    /// <summary>One result per row.</summary>
    Simple,

    /// <summary>Single query with collections: consecutive rows with the same root identifier make one result.</summary>
    SingleQueryCollections,

    /// <summary>AsSplitQuery: the root statement, then one statement per collection, stitched by identifiers.</summary>
    Split,
}

/// <summary>
/// A compiled query (QRY-10): the provider-rendered statements, the compiled shapers and the cardinality. Plans are
/// immutable and shared by all executions with the same expression shape.
/// </summary>
internal sealed class QueryPlan
{
    public required StatementPlan[] Statements { get; init; }

    public required Func<ShaperContext, DbDataReader, object?> Shaper { get; init; }

    /// <summary>
    /// The client code of the projection when it must wait for the result's collections (QRY-8): then <see cref="Shaper"/>
    /// returns the values read from the result's first row, and this runs over them once all its rows were read.
    /// </summary>
    public Func<ShaperContext, object?[], object?>? Finish { get; init; }

    public required CollectionNode[] Nodes { get; init; }

    public required ShapingMode Mode { get; init; }

    /// <summary>The ordinals of the root identifier (SingleQueryCollections).</summary>
    public int[] RootKeyOrdinals { get; init; } = [];

    public required ResultCardinality Cardinality { get; init; }

    public bool ThrowOnEmptyScalar { get; init; }

    public required Type ElementType { get; init; }

    /// <summary>Parameters computed per execution (filter values from the context, LIKE patterns, …), in dependency order.</summary>
    public RuntimeParameter[] RuntimeParameters { get; init; } = [];

    /// <summary>The names of the parameters whose values are lists, read once per execution (<see cref="ParameterValues.CopySequences"/>).</summary>
    public string[] CollectionParameters => field ??= Statements.SelectMany(s => s.CollectionParameters).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>REL-5: the single query includes two or more collection navigations and AsSingleQuery() was not called.</summary>
    public bool WarnMultipleCollections { get; init; }

    /// <summary>
    /// The loggers that logged the REL-5 warning for this plan: it is logged once per plan and logger factory (EF Core
    /// logs it when it compiles a query, and caches compiled queries per logger configuration).
    /// </summary>
    public System.Runtime.CompilerServices.ConditionalWeakTable<object, object> WarningLoggedBy
        => field ?? Interlocked.CompareExchange(ref field, new(), null) ?? field;

    /// <summary>The query printed in the REL-5 warning; printed only when the warning is logged.</summary>
    public System.Linq.Expressions.Expression? WarningQuery { get; init; }

    private string? _warningQueryText;

    /// <summary>The text of <see cref="WarningQuery"/>, printed once on first use.</summary>
    public string WarningQueryText() => _warningQueryText ??= ExpressionPrinter.PrintForLog(WarningQuery);

    /// <summary>The client code of the final projection (QRY-8), or <see langword="null"/> when SQL computes everything.</summary>
    public ClientEvaluation? ClientEvaluation { get; init; }

    /// <summary>The SQL of the first statement (the plan's main SQL).</summary>
    public SelectExpression Select => Statements[0].Select;

    public ShaperContext CreateShaperContext(QueryContext queryContext)
        => new(queryContext, Nodes.Length) { Nodes = Nodes };

    /// <summary>
    /// Completes a result whose rows were all read (QRY-8): finishes the collections being filled, then runs the deferred
    /// client code of the projection.
    /// </summary>
    public object? Complete(ShaperContext shaper, object? shaped)
    {
        shaper.CompleteCollections();
        return Finish is null ? shaped : Finish(shaper, (object?[])shaped!);
    }

    /// <summary>Completes the results of a split query, after all its statements were read.</summary>
    public void CompleteAll(ShaperContext shaper, List<object?> results)
    {
        shaper.CompleteCollections();
        if (Finish is null)
        {
            return;
        }

        for (var i = 0; i < results.Count; i++)
        {
            results[i] = Finish(shaper, (object?[])results[i]!);
        }
    }
}

/// <summary>
/// The <c>TagWith</c> comments of a plan (QRY-12), rendered per execution from the tag values (A-2): a tag is not part of
/// the plan, so queries that differ only in their tags share one plan. The comments come first, as
/// <see cref="QuerySqlGenerator"/> renders literal tags: one <c>-- line</c> per line of each tag, then an empty line. The
/// last rendering is reused while the tags and the statement text stay the same.
/// </summary>
internal sealed class TagPrefix
{
    private readonly string[] _names;
    private Rendered? _last;

    private TagPrefix(string[] names) => _names = names;

    /// <summary>The prefix for the given tag parameters, or <see langword="null"/> when there are none.</summary>
    public static TagPrefix? Create(List<string> parameterNames) => parameterNames.Count == 0 ? null : new TagPrefix([.. parameterNames]);

    public GeneratedSql Apply(GeneratedSql sql, IReadOnlyDictionary<string, object?> values)
    {
        var last = Volatile.Read(ref _last);
        if (last is not null && ReferenceEquals(last.Statement, sql) && SameTags(last.Tags, values))
        {
            return last.Sql;
        }

        var tags = new string[_names.Length];
        var builder = new StringBuilder();
        for (var i = 0; i < _names.Length; i++)
        {
            tags[i] = values.TryGetValue(_names[i], out var value) ? value as string ?? string.Empty : string.Empty;
            foreach (var line in QuerySqlGenerator.SplitCommentLines(tags[i]))
            {
                builder.Append("-- ").Append(line).Append('\n');
            }
        }

        builder.Append('\n').Append(sql.CommandText);
        var tagged = new GeneratedSql(builder.ToString(), sql.Parameters) { CollectionParameters = sql.CollectionParameters };
        Volatile.Write(ref _last, new Rendered(sql, tags, tagged));
        return tagged;
    }

    private bool SameTags(string[] tags, IReadOnlyDictionary<string, object?> values)
    {
        for (var i = 0; i < _names.Length; i++)
        {
            if (!values.TryGetValue(_names[i], out var value) || !string.Equals(value as string ?? string.Empty, tags[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record Rendered(GeneratedSql Statement, string[] Tags, GeneratedSql Sql);
}

/// <summary>A compiled ExecuteUpdate/ExecuteDelete (WRT-5).</summary>
internal sealed class WritePlan
{
    private readonly GeneratedSql? _sql;
    private readonly DatabaseProvider _provider;

    public WritePlan(SqlCommandExpression command, DatabaseProvider provider, RuntimeParameter[] runtimeParameters, Metadata.IEntityType? entityType = null)
    {
        Command = command;
        EntityType = entityType;
        (Operation, TableName) = command switch
        {
            UpdateFromQueryCommand update => ("UPDATE", update.Target.Name),
            DeleteFromQueryCommand delete => ("DELETE", delete.Target.Name),
            _ => ("EXECUTE", null),
        };
        _provider = provider;
        RuntimeParameters = runtimeParameters;
        var generator = provider.CreateQuerySqlGenerator();
        ParameterPrefix = generator.ParameterPrefix;
        SelectsRowCount = generator.WriteCommandsSelectRowCount;
        CollectionParameters = CollectionParameterFinder.Find(command).Select(p => p.Name).ToArray();
        if (CollectionParameters.Length == 0 || !generator.RequiresCollectionValues)
        {
            _sql = generator.Generate(command);
        }
    }

    public SqlCommandExpression Command { get; }

    /// <summary>The entity type written, when known.</summary>
    public Metadata.IEntityType? EntityType { get; }

    /// <summary><c>UPDATE</c> or <c>DELETE</c>, for diagnostics.</summary>
    public string Operation { get; }

    /// <summary>The table written.</summary>
    public string? TableName { get; }

    public string ParameterPrefix { get; }

    public RuntimeParameter[] RuntimeParameters { get; }

    /// <summary>The names of the parameters whose values are lists, read once per execution (<see cref="ParameterValues.CopySequences"/>).</summary>
    public string[] CollectionParameters { get; }

    /// <summary>Whether the command selects its own affected-row count (SQL Server), read with ExecuteScalar.</summary>
    public bool SelectsRowCount { get; }

    /// <summary>The <c>TagWith</c> comments rendered before the command per execution (A-2), if any.</summary>
    public TagPrefix? Tags { get; init; }

    public GeneratedSql GetSql(IReadOnlyDictionary<string, object?> values)
    {
        var sql = _sql ?? _provider.CreateQuerySqlGenerator().Generate(Command, values);
        return Tags is null ? sql : Tags.Apply(sql, values);
    }

    public DbCommand CreateCommand(ConnectionLease lease, QueryContext queryContext, int? commandTimeout)
    {
        var sql = GetSql(queryContext.ParameterValues);
        var command = lease.CreateCommand(sql.CommandText, commandTimeout);
        StatementPlan.AddParameters(command, sql, queryContext.ParameterValues, ParameterPrefix, _provider);
        return command;
    }

    /// <summary>Applies the provider's post-processing to the source query and the setter values of a write command.</summary>
    public static SqlCommandExpression PostProcess(SqlCommandExpression command, DatabaseProvider provider)
    {
        switch (command)
        {
            case DeleteFromQueryCommand delete:
                return new DeleteFromQueryCommand(delete.Target, (SelectExpression)provider.PostProcess(delete.Source));
            case UpdateFromQueryCommand update:
            {
                var values = (SelectExpression)provider.PostProcess(
                    new SelectExpression(update.Setters.Select(s => new ProjectionExpression(s.Value, s.Column.Name)).ToList(), []));
                var setters = update.Setters.Select((s, i) => new ColumnValueSetter(s.Column, values.Projections[i].Expression)).ToList();
                return new UpdateFromQueryCommand(update.Target, (SelectExpression)provider.PostProcess(update.Source), setters);
            }

            default:
                return command;
        }
    }
}
