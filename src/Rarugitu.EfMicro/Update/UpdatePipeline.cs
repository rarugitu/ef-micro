using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Building;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Implements entity writes. Insert SQL is built once per entity type (all values are parameters) and reused.
/// </summary>
internal sealed class UpdatePipeline(ContextServices services) : IUpdatePipeline
{
    private readonly ConcurrentDictionary<IEntityType, InsertPlan> _insertPlans = new();

    public async Task InsertAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var entityType = services.Model.GetEntityType(typeof(TEntity));
        var plan = _insertPlans.GetOrAdd(entityType, CreateInsertPlan);

        GenerateClientValues(plan, entity);

        await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);
        await using var command = lease.CreateCommand(plan.Sql.CommandText, context.Options.Provider!.CommandTimeout);
        for (var i = 0; i < plan.Values.Count; i++)
        {
            var property = plan.Values[i];
            var parameter = plan.Sql.Parameters[i];
            command.Parameters.Add(property.TypeMapping.CreateParameter(command, plan.ParameterPrefix + parameter.Name, ((Property)property).GetValueFromEntity(entity), parameter.IsNullable));
        }

        var logger = context.Options.Logger;
        var start = Stopwatch.GetTimestamp();
        var rows = 0;
        try
        {
            if (plan.Returning.Count == 0)
            {
                rows = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new MicroUpdateException(
                        $"EF Micro: the INSERT into '{entityType.TableName}' did not return the generated values.", entityType.ClrType, KeyValues(entityType, entity));
                }

                rows = 1;
                for (var i = 0; i < plan.Returning.Count; i++)
                {
                    var property = plan.Returning[i];
                    SetValue(property, entity, property.TypeMapping.ReadValue(reader, i));
                }
            }
        }
        catch (DbException e)
        {
            logger.CommandError(command, start, e);
            throw new MicroUpdateException(
                $"EF Micro: inserting a '{entityType.DisplayName}' into '{entityType.TableName}' failed: {e.Message}", entityType.ClrType, KeyValues(entityType, entity), e);
        }

        logger.CommandExecuted(command, start, rows);
    }

    public Task InsertRangeAsync<TEntity>(MicroContext context, IEnumerable<TEntity> entities, CancellationToken cancellationToken)
        where TEntity : class
        => throw new NotImplementedException("EF Micro: InsertRangeAsync not implemented yet (WRT-2).");

    public Task UpdateAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class
        => throw new NotImplementedException("EF Micro: UpdateAsync not implemented yet (WRT-3).");

    public Task UpdateAsync<TEntity>(MicroContext context, TEntity entity, LambdaExpression properties, CancellationToken cancellationToken)
        where TEntity : class
        => throw new NotImplementedException("EF Micro: partial UpdateAsync not implemented yet (WRT-9).");

    public Task DeleteAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class
        => throw new NotImplementedException("EF Micro: DeleteAsync not implemented yet (WRT-4).");

    /// <summary>Builds the provider's INSERT for <paramref name="entityType"/> (exposed for SQL text tests).</summary>
    internal InsertPlan CreateInsertPlan(IEntityType entityType)
    {
        if (entityType.IsKeyless)
        {
            throw new InvalidOperationException(
                $"EF Micro: '{entityType.DisplayName}' is keyless{(entityType.IsView ? " (mapped to a view)" : string.Empty)} and cannot be inserted. Keyless entity types are read-only.");
        }

        if (entityType.QueryFilters.Any(f => f.ApplyToWrites))
        {
            throw new NotImplementedException("EF Micro: query filters with applyToWrites on inserts not implemented yet (FLT-4).");
        }

        var table = new TableExpression(entityType.TableName, entityType.Schema, string.Empty);
        var values = new List<IProperty>();
        var setters = new List<ColumnValueSetter>();
        var returning = new List<IProperty>();
        var returningColumns = new List<ColumnExpression>();
        foreach (var property in entityType.ColumnProperties)
        {
            var column = new ColumnExpression(property.ColumnName, string.Empty, property.ClrType, property.TypeMapping, property.IsNullable);
            if (IsStoreGeneratedOnInsert(property))
            {
                returning.Add(property);
                returningColumns.Add(column);
                continue;
            }

            var nullable = property.IsNullable || property.ComplexPath.Any(c => c.IsNullable);
            var parameter = new SqlParameterExpression("p" + values.Count, property.ClrType, property.TypeMapping, nullable);
            values.Add(property);
            setters.Add(new ColumnValueSetter(column, parameter));
        }

        var provider = services.Provider;
        var command = new InsertCommand(table, setters, returningColumns, entityType.Triggers.Count > 0);
        var sql = provider.UpdateSqlGenerator.Generate(command);
        return new InsertPlan(sql, provider.CreateQuerySqlGenerator().ParameterPrefix, values, returning);
    }

    private static bool IsStoreGeneratedOnInsert(IProperty property)
        => property.IsRowVersion || (property.ValueGenerated != ValueGenerated.Never && !property.IsClientGenerated);

    private static void GenerateClientValues(InsertPlan plan, object entity)
    {
        foreach (var property in plan.Values)
        {
            if (property.IsClientGenerated && ModelFinalizer.Unwrap(property.ClrType) == typeof(Guid))
            {
                var current = ((Property)property).GetValueFromEntity(entity);
                if (current is null || (Guid)current == Guid.Empty)
                {
                    SetValue(property, entity, Guid.CreateVersion7());
                }
            }
        }
    }

    private static void SetValue(IProperty property, object entity, object? value)
    {
        if (!property.Accessor.CanSet)
        {
            throw new InvalidOperationException(
                $"EF Micro: cannot write the generated value of '{property.DeclaringType.DisplayName}.{property.Name}' back to the entity because it has no setter or backing field. Add a setter (it may be private or init).");
        }

        property.Accessor.SetValue(entity, value);
    }

    private static object?[] KeyValues(IEntityType entityType, object entity)
        => entityType.PrimaryKey is { } key ? key.Properties.Select(p => ((Property)p).GetValueFromEntity(entity)).ToArray() : [];
}

/// <summary>A cached INSERT for one entity type.</summary>
internal sealed record InsertPlan(GeneratedSql Sql, string ParameterPrefix, IReadOnlyList<IProperty> Values, IReadOnlyList<IProperty> Returning);
