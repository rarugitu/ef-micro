using System.Data.Common;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Query.Translation;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>Per-execution state: the context and the parameter values extracted from the query.</summary>
internal sealed class QueryContext(MicroContext context, IReadOnlyDictionary<string, object?> parameterValues)
{
    public MicroContext Context { get; } = context;

    public IReadOnlyDictionary<string, object?> ParameterValues { get; } = parameterValues;
}

/// <summary>Builds one result element from the current row.</summary>
internal abstract class QueryShaper
{
    public abstract object? Shape(QueryContext queryContext, DbDataReader reader);
}

internal sealed class EntityShaper(EntityMaterializer materializer, int offset) : QueryShaper
{
    public override object? Shape(QueryContext queryContext, DbDataReader reader) => materializer.Materialize(reader, offset);
}

internal sealed class ScalarShaper(TypeMapping mapping, int ordinal) : QueryShaper
{
    public override object? Shape(QueryContext queryContext, DbDataReader reader) => mapping.ReadValue(reader, ordinal);
}

/// <summary>
/// A compiled query (QRY-10): the provider-rendered SQL, the shaper and the cardinality. Plans are immutable and shared
/// by all executions with the same expression shape.
/// </summary>
internal sealed class QueryPlan(SelectExpression select, GeneratedSql sql, string parameterPrefix, QueryShaper shaper, ResultCardinality cardinality, Type elementType)
{
    public SelectExpression Select { get; } = select;

    public GeneratedSql Sql { get; } = sql;

    public string ParameterPrefix { get; } = parameterPrefix;

    public QueryShaper Shaper { get; } = shaper;

    public ResultCardinality Cardinality { get; } = cardinality;

    public Type ElementType { get; } = elementType;

    /// <summary>Creates the ADO.NET command with this execution's parameter values.</summary>
    public DbCommand CreateCommand(ConnectionLease lease, QueryContext queryContext, int? commandTimeout)
    {
        var command = lease.CreateCommand(Sql.CommandText, commandTimeout);
        foreach (var parameter in Sql.Parameters)
        {
            if (!queryContext.ParameterValues.TryGetValue(parameter.Name, out var value))
            {
                throw new InvalidOperationException($"EF Micro: no value was extracted for the query parameter '{parameter.Name}'.");
            }

            var mapping = parameter.TypeMapping ?? throw new InvalidOperationException($"EF Micro: the parameter '{parameter.Name}' has no type mapping.");
            command.Parameters.Add(mapping.CreateParameter(command, ParameterPrefix + parameter.Name, value, parameter.IsNullable));
        }

        return command;
    }
}
