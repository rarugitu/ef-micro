using System.Data.Common;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// FLT-5: the <c>applyToWrites</c> query filters of an entity type as a predicate over a single table, for the
/// single-row UPDATE/DELETE commands of the update pipeline. Obtain it with
/// <c>IQueryPipeline.TranslateWriteFilters(entityType, tableAlias)</c>; it is cached and immutable.
/// </summary>
/// <remarks>
/// Usage: AND <see cref="Predicate"/> into the command's WHERE clause and render it with the provider's query SQL
/// generator; then add the parameter values for the executing context with <see cref="AddParameters"/> (or read them
/// from <see cref="ComputeParameterValues"/>). Parameter names start with <c>__ef_filter_</c>, so they never collide
/// with the update pipeline's own parameters.
/// </remarks>
internal sealed class WriteFilter
{
    private readonly RuntimeParameter[] _runtimeParameters;

    private WriteFilter(SqlExpression predicate, IReadOnlyList<SqlParameterExpression> parameters, RuntimeParameter[] runtimeParameters)
    {
        Predicate = predicate;
        Parameters = parameters;
        _runtimeParameters = runtimeParameters;
    }

    /// <summary>The predicate (already post-processed for the provider, e.g. SQL Server boolean comparisons).</summary>
    public SqlExpression Predicate { get; }

    /// <summary>The parameters <see cref="Predicate"/> references, with their type mappings.</summary>
    public IReadOnlyList<SqlParameterExpression> Parameters { get; }

    /// <summary>Computes the parameter values for the executing context (FLT-3: each context instance has its own values).</summary>
    public IReadOnlyDictionary<string, object?> ComputeParameterValues(MicroContext context)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in _runtimeParameters)
        {
            values[parameter.Name] = parameter.Compute(context, values);
        }

        return values;
    }

    /// <summary>Adds the parameters of <see cref="Predicate"/> to <paramref name="command"/> with the values for <paramref name="context"/>.</summary>
    public void AddParameters(DbCommand command, MicroContext context, string parameterPrefix)
    {
        var values = ComputeParameterValues(context);
        foreach (var parameter in Parameters)
        {
            var mapping = parameter.TypeMapping ?? throw new InvalidOperationException($"EF Micro: the filter parameter '{parameter.Name}' has no type mapping.");
            command.Parameters.Add(mapping.CreateParameter(command, parameterPrefix + parameter.Name, values.GetValueOrDefault(parameter.Name), parameter.IsNullable));
        }
    }

    internal static WriteFilter? Create(ContextServices services, IEntityType entityType, string tableAlias)
    {
        if (!entityType.QueryFilters.Any(f => f.ApplyToWrites))
        {
            return null;
        }

        var context = new QueryCompilationContext(services);
        var translator = new QueryTranslator(context);
        var owner = new ShapedQuery(new SelectExpression([], [new TableExpression(entityType.TableName, entityType.Schema, tableAlias)]), Expression.Empty());
        var columns = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
        foreach (var property in entityType.ColumnProperties)
        {
            var nullable = property.IsNullable || property.ComplexPath.Any(c => c.IsNullable);
            columns[property] = new ColumnExpression(property.ColumnName, tableAlias, property.ClrType, property.TypeMapping, nullable);
        }

        var binding = new EntityBinding(entityType, columns, isNullable: false, owner);
        owner.Projection = binding;
        var predicate = translator.TranslateFilters(binding, f => f.ApplyToWrites);
        if (predicate is null)
        {
            return null;
        }

        if (owner.Select.Tables.Count > 1)
        {
            throw new NotSupportedException(
                $"EF Micro: the write filters of '{entityType.DisplayName}' use navigations, which single-row UPDATE/DELETE commands cannot apply (FLT-5). "
                + "Write the filter over the entity's own columns.");
        }

        predicate = new TypeMappingFinalizer(services.Provider.SqlExpressionFactory).Visit(predicate)!;

        // Post-process like a query predicate (SQL Server converts boolean values to search conditions).
        var processed = (SelectExpression)services.Provider.PostProcess(new SelectExpression([], [], predicate));
        predicate = processed.Predicate!;
        var parameters = new ParameterCollector();
        parameters.Visit(predicate);
        return new WriteFilter(predicate, parameters.Parameters, context.RuntimeParameters.Values.ToArray());
    }

    private sealed class ParameterCollector : SqlExpressionVisitor
    {
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        public List<SqlParameterExpression> Parameters { get; } = [];

        protected internal override SqlExpression VisitParameter(SqlParameterExpression node)
        {
            if (_names.Add(node.Name))
            {
                Parameters.Add(node);
            }

            return node;
        }
    }
}
