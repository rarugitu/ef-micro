using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Execution;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Implements entity writes (WRT-*, CON-*, FLT-5, TX-1). Every write runs immediately; nothing is tracked. SQL is built
/// once per entity type and shape (<see cref="EntityWritePlans"/>), so a warm write only reads the entity through the
/// property accessors, sets parameter values and executes.
/// </summary>
internal sealed class UpdatePipeline(ContextServices services) : IUpdatePipeline
{
    /// <summary>
    /// Parameters kept free below the provider limit: SQL Server sends parameterized batches through sp_executesql,
    /// whose own two parameters count towards the 2,100 limit.
    /// </summary>
    private const int ReservedParameters = 2;

    private readonly ConcurrentDictionary<IEntityType, EntityWritePlans> _plans = new();

    /// <summary>The FLT-5 translator; replaceable so the query area's filter translation can be plugged in.</summary>
    internal IWriteFilterTranslator WriteFilterTranslator { get; set; } = new WriteFilterTranslator(services);

    // ------------------------------------------------------------------ insert (WRT-1, WRT-2)

    public Task InsertAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class
        => InsertAsync(context, entity, null, cancellationToken);

    // rangeOffset: 0 for a range of one entity, null for InsertAsync (see ExecuteInsertAsync).
    private async Task InsertAsync<TEntity>(MicroContext context, TEntity entity, int? rangeOffset, CancellationToken cancellationToken)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var plans = GetPlans(typeof(TEntity));
        var plan = GetInsertPlan(plans);
        GenerateClientValues(context, plan, entity);

        var values = ReadInsertValues(plan, entity);
        await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);

        // In a transaction a savepoint undoes a failed write, so the transaction stays usable (TX-1, also on PostgreSQL).
        await using var savepoint = await lease.BeginStatementSavepointAsync(plan.ReadsBackSeparately, rangeOffset is null ? "InsertAsync" : "InsertRangeAsync", cancellationToken).ConfigureAwait(false);
        await using var command = lease.CreateCommand(savepoint.Wrap(plan.Sql.CommandText, plan.ReadsConvertedValues), context.Options.Provider!.CommandTimeout);
        AddInsertParameters(command, plan, values, 0);

        var generated = plan.Returning.Count == 0 ? [] : new object?[plan.Returning.Count];
        try
        {
            await ExecuteInsertAsync(context, lease, plans.EntityType, plan, command, [entity], generated, rangeOffset, new CommandInfo("INSERT", plan.Table.Name), cancellationToken, savepoint)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            savepoint.Fail(e);
            throw;
        }

        lease.Complete();
        WriteBack(plan.Returning, entity, generated, 0);
    }

    public async Task InsertRangeAsync<TEntity>(MicroContext context, IEnumerable<TEntity> entities, CancellationToken cancellationToken)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entities);
        var list = entities as IReadOnlyList<TEntity> ?? entities.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is null)
            {
                throw new ArgumentException($"EF Micro: InsertRangeAsync was passed a null entity at index {i}.", nameof(entities));
            }
        }

        if (list.Count == 0)
        {
            return;
        }

        if (list.Count == 1)
        {
            await InsertAsync(context, list[0], 0, cancellationToken).ConfigureAwait(false);
            return;
        }

        var plans = GetPlans(typeof(TEntity));
        var plan = GetInsertPlan(plans);
        if (plan.HasClientGeneratedValues)
        {
            foreach (var entity in list)
            {
                GenerateClientValues(context, plan, entity);
            }
        }

        var provider = context.Options.Provider!;
        var rowsPerBatch = RowsPerBatch(plans.EntityType, plan, provider);
        var returningCount = plan.Returning.Count;
        var generated = returningCount == 0 ? [] : new object?[list.Count * returningCount];
        var rowValues = new object?[plan.Values.Count];

        await using (var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false))
        {
            // Several statements: atomic as a whole (TX-1). Generated values are written back only after the commit, so
            // a failed range leaves the entities without database-generated values.
            await using var atomic = await lease.BeginAtomicWriteAsync(cancellationToken).ConfigureAwait(false);
            for (var offset = 0; offset < list.Count; offset += rowsPerBatch)
            {
                var rows = Math.Min(rowsPerBatch, list.Count - offset);
                var sql = GetInsertBatchSql(plans, plan, rows);
                await using var command = lease.CreateCommand(sql.CommandText, provider.CommandTimeout);
                for (var row = 0; row < rows; row++)
                {
                    ReadInsertValues(plan, list[offset + row], rowValues);
                    AddInsertParameters(command, plan, rowValues, row);
                }

                var info = new CommandInfo(rows > 1 ? "BATCH INSERT" : "INSERT", plan.Table.Name, rows);
                await ExecuteInsertAsync(context, lease, plans.EntityType, plan, command, Slice(list, offset, rows), generated, offset, info, cancellationToken)
                    .ConfigureAwait(false);
            }

            await CommitAsync(context, atomic, plans.EntityType, null, "inserting", "InsertRangeAsync", cancellationToken).ConfigureAwait(false);
            lease.Complete();
        }

        if (returningCount > 0)
        {
            for (var i = 0; i < list.Count; i++)
            {
                WriteBack(plan.Returning, list[i], generated, i);
            }
        }
    }

    // rangeOffset: for InsertRangeAsync, the index of entities[0] in the range (for MicroUpdateException.EntityIndex);
    // null for InsertAsync.
    private static async Task ExecuteInsertAsync(
        MicroContext context,
        ConnectionLease lease,
        IEntityType entityType,
        InsertPlan plan,
        DbCommand command,
        IReadOnlyList<object> entities,
        object?[] generated,
        int? rangeOffset,
        CommandInfo info,
        CancellationToken cancellationToken,
        AtomicWrite? statementSavepoint = null)
    {
        var offset = rangeOffset ?? 0;
        var scope = await CommandScope.StartAsync(context, command, info, cancellationToken).ConfigureAwait(false);
        scope.Begin();
        int rows;

        // The row whose statement is being read. Every statement of a read-back command returns a result set, in order,
        // so a provider error reported while reading statement i belongs to row i (W-13).
        var current = -1;
        try
        {
            if (plan.Returning.Count == 0 && !plan.SelectsRowCount)
            {
                // PostgreSQL: the affected rows of INSERTs are their own rows, without rows written by triggers.
                rows = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (rows != entities.Count)
                {
                    throw NotInserted(entityType, plan, entities, rangeOffset, rows);
                }
            }
            else
            {
                current = 0;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                statementSavepoint?.Executed();
                var count = plan.Returning.Count;
                for (var row = 0; row < entities.Count; row++)
                {
                    current = row;
                    if ((row > 0 && !await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
                        || !await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var missing = count == 0 ? "the number of inserted rows" : "the generated values";
                        throw new MicroUpdateException(
                            $"EF Micro: the INSERT into '{plan.Table.Name}' did not return {missing} of row {offset + row}."
                            + (plan.ReadsBackSeparately ? " A trigger may have skipped or removed the row, or an INSTEAD OF trigger stored it under a key that cannot be read back." : string.Empty),
                            entityType.ClrType,
                            KeyValues(entityType, entities[row]))
                        {
                            EntityIndex = rangeOffset + row,
                        };
                    }

                    if (count == 0)
                    {
                        // SQL Server: the statement's own SELECT @@ROWCOUNT.
                        var inserted = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
                        if (inserted != 1)
                        {
                            throw NotInserted(entityType, plan, [entities[row]], rangeOffset + row, inserted);
                        }

                        continue;
                    }

                    var start = (offset + row) * count;
                    for (var i = 0; i < count; i++)
                    {
                        generated[start + i] = plan.Returning[i].TypeMapping.ReadValue(reader, i);
                    }
                }

                rows = entities.Count;
            }
        }
        catch (Exception e)
        {
            // Before the hooks: one that throws must not hide that the savepoint has to undo the write.
            statementSavepoint?.Fail(e);
            await scope.FailAsync(e).ConfigureAwait(false);
            if (lease.ExplainCommandError(e, rangeOffset is null ? "InsertAsync" : "InsertRangeAsync", cancellationToken) is { } explained)
            {
                throw explained;
            }

            var failed = current >= 0 ? current : entities.Count == 1 ? 0 : -1;
            if (Wrap(
                    e,
                    entityType,
                    failed >= 0 ? entities[failed] : null,
                    "inserting",
                    context.Options.IsSensitiveDataLoggingEnabled,
                    error => StoreGeneratedKeyHint(context, entityType, plan, error),
                    failed >= 0 ? rangeOffset + failed : null) is { } wrapped)
            {
                throw wrapped;
            }

            throw;
        }

        // The write is done before the executed hooks run, as for UpdateAsync/DeleteAsync and outside a transaction: a
        // hook that throws does not undo it (on PostgreSQL the savepoint is already released by the command itself).
        if (statementSavepoint is not null)
        {
            await CommitAsync(context, statementSavepoint, entityType, entities[0], "inserting", rangeOffset is null ? "InsertAsync" : "InsertRangeAsync", cancellationToken)
                .ConfigureAwait(false);
        }

        await scope.CompleteAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// W-13: an INSERT that reports fewer rows than it was sent (a <c>BEFORE INSERT</c> trigger returning NULL or a rule
    /// that skipped it) fails instead of leaving the caller with an entity that was never stored. SQL Server counts a row
    /// that an <c>INSTEAD OF</c> trigger skipped as inserted, so only a read-back can detect that.
    /// </summary>
    private static MicroUpdateException NotInserted(IEntityType entityType, InsertPlan plan, IReadOnlyList<object> entities, int? index, int rows)
    {
        var subject = entities.Count == 1
            ? index is { } i ? $"the '{entityType.DisplayName}' at index {i} of the range" : $"a '{entityType.DisplayName}'"
            : $"{entities.Count} '{entityType.DisplayName}' entities (indexes {index} to {index + entities.Count - 1} of the range)";
        var outcome = rows < 0
            ? "the database did not report the number of inserted rows"
            : $"the database inserted {rows} row{(rows == 1 ? string.Empty : "s")} instead of {entities.Count}";
        return new MicroUpdateException(
            $"EF Micro: inserting {subject} into '{plan.Table.Name}' failed: {outcome}. A trigger or rule may have skipped the row; the entity is not stored as given.",
            entityType.ClrType,
            entities.Count == 1 ? KeyValues(entityType, entities[0]) : null)
        {
            EntityIndex = entities.Count == 1 ? index : null,
        };
    }

    /// <summary>
    /// W-11: a NOT NULL violation on a key EF Micro treats as store-generated (so it does not send its value) usually
    /// means the column has no identity or default: say how to make the key client-assigned.
    /// </summary>
    private static string? StoreGeneratedKeyHint(MicroContext context, IEntityType entityType, InsertPlan plan, DbException error)
    {
        if (context.Options.Provider!.GetNotNullViolationColumn(error) is not { } column)
        {
            return null;
        }

        foreach (var property in plan.Returning)
        {
            if (property.IsPrimaryKey && !property.IsRowVersion && (column.Length == 0 || string.Equals(column, property.ColumnName, StringComparison.OrdinalIgnoreCase)))
            {
                return $"'{entityType.DisplayName}.{property.Name}' is a key that EF Micro treats as generated by the database (identity or default), so its value is not sent. "
                       + "If the column has no identity or default, mark the property [DatabaseGenerated(DatabaseGeneratedOption.None)] or configure ValueGeneratedNever() and assign the key yourself.";
            }
        }

        return null;
    }

    /// <summary>The largest number of rows per command that stays within the parameter limit and the batch size (WRT-2).</summary>
    private static int RowsPerBatch(IEntityType entityType, InsertPlan plan, Providers.DatabaseProvider provider)
    {
        var maxBatch = Math.Max(1, provider.MaxBatchSize);
        var parametersPerRow = plan.Values.Count;
        if (parametersPerRow == 0)
        {
            return maxBatch;
        }

        var limit = provider.MaxParameterCount - ReservedParameters;
        if (parametersPerRow > limit)
        {
            throw new InvalidOperationException(
                $"EF Micro: inserting a '{entityType.DisplayName}' needs {parametersPerRow} parameters, more than the {provider.Name} limit of {provider.MaxParameterCount}.");
        }

        return Math.Clamp(limit / parametersPerRow, 1, maxBatch);
    }

    private GeneratedSql GetInsertBatchSql(EntityWritePlans plans, InsertPlan plan, int rows)
        => rows == 1
            ? plan.Sql
            : plans.InsertBatches.GetOrAdd(rows, static (count, state) => state.Self.RenderInsertBatch(state.Plan, count), (Self: this, Plan: plan));

    private GeneratedSql RenderInsertBatch(InsertPlan plan, int rows)
    {
        var commands = new InsertCommand[rows];
        var perRow = plan.Values.Count;
        for (var row = 0; row < rows; row++)
        {
            var setters = new ColumnValueSetter[perRow];
            for (var i = 0; i < perRow; i++)
            {
                setters[i] = new ColumnValueSetter(plan.ValueColumns[i], CreateParameter(row * perRow + i, plan.Values[i]));
            }

            commands[row] = new InsertCommand(plan.Table, setters, plan.ReturningColumns, plan.HasTriggers) { KeyColumns = plan.KeyColumns };
        }

        return services.Provider.UpdateSqlGenerator.GenerateBatch(commands);
    }

    private InsertPlan GetInsertPlan(EntityWritePlans plans) => plans.Insert ??= CreateInsertPlan(plans.EntityType);

    /// <summary>Builds the provider's INSERT for <paramref name="entityType"/> (exposed for SQL text tests).</summary>
    internal InsertPlan CreateInsertPlan(IEntityType entityType)
    {
        EnsureWritable(entityType, "inserted");

        // Inserts are never constrained by query filters (FLT-6).
        var table = new TableExpression(entityType.TableName, entityType.Schema, string.Empty);
        var values = new List<IProperty>();
        var valueColumns = new List<ColumnExpression>();
        var setters = new List<ColumnValueSetter>();
        var returning = new List<IProperty>();
        var returningColumns = new List<ColumnExpression>();
        foreach (var property in entityType.ColumnProperties)
        {
            var column = Column(property);
            if (IsStoreGeneratedOnInsert(property))
            {
                returning.Add(property);
                returningColumns.Add(column);
                continue;
            }

            setters.Add(new ColumnValueSetter(column, CreateParameter(values.Count, property)));
            values.Add(property);
            valueColumns.Add(column);
        }

        var provider = services.Provider;
        var hasTriggers = entityType.Triggers.Count > 0;
        var keyColumns = entityType.PrimaryKey!.Properties.Select(Column).ToArray();
        var command = new InsertCommand(table, setters, returningColumns, hasTriggers) { KeyColumns = keyColumns };
        var sql = provider.UpdateSqlGenerator.Generate(command);
        return new InsertPlan(sql, ParameterPrefix, table, values, valueColumns, returning, returningColumns, keyColumns, hasTriggers)
        {
            ReadsBackSeparately = returningColumns.Count > 0 && provider.UpdateSqlGenerator.ReadsBackSeparately(command),
            SelectsRowCount = returningColumns.Count == 0 && provider.UpdateSqlGenerator.SelectsRowCount(command),
        };
    }

    private static object?[] ReadInsertValues(InsertPlan plan, object entity, object?[]? buffer = null)
    {
        var values = buffer ?? new object?[plan.Values.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ReadValue(plan.Values[i], entity);
        }

        return values;
    }

    private static void AddInsertParameters(DbCommand command, InsertPlan plan, object?[] values, int row)
    {
        var properties = plan.Values;
        var first = row * properties.Count;
        for (var i = 0; i < properties.Count; i++)
        {
            var property = properties[i];
            command.Parameters.Add(property.TypeMapping.CreateParameter(
                command,
                plan.ParameterPrefix + "p" + (first + i).ToString(CultureInfo.InvariantCulture),
                values[i],
                IsNullableColumn(property)));
        }
    }

    // ------------------------------------------------------------------ update and delete (WRT-3, WRT-4, WRT-9)

    public Task UpdateAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var plans = GetPlans(typeof(TEntity));
        var plan = GetUpdatePlan(plans, context);
        return ExecuteKeyedAsync(context, plans.EntityType, plan, entity, cancellationToken);
    }

    public Task UpdateAsync<TEntity>(MicroContext context, TEntity entity, LambdaExpression properties, CancellationToken cancellationToken)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(properties);
        var plans = GetPlans(typeof(TEntity));
        var plan = GetPartialUpdatePlan(plans, properties, context);
        return ExecuteKeyedAsync(context, plans.EntityType, plan, entity, cancellationToken);
    }

    public Task DeleteAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var plans = GetPlans(typeof(TEntity));
        var plan = GetDeletePlan(plans, context);
        return ExecuteKeyedAsync(context, plans.EntityType, plan, entity, cancellationToken);
    }

    /// <summary>The UPDATE of all columns (exposed for SQL text tests).</summary>
    internal KeyedWritePlan GetUpdatePlan(IEntityType entityType, MicroContext context) => GetUpdatePlan(GetPlans(entityType), context);

    /// <summary>A partial UPDATE (exposed for SQL text tests).</summary>
    internal KeyedWritePlan GetPartialUpdatePlan(IEntityType entityType, LambdaExpression properties, MicroContext context)
        => GetPartialUpdatePlan(GetPlans(entityType), properties, context);

    /// <summary>The DELETE (exposed for SQL text tests).</summary>
    internal KeyedWritePlan GetDeletePlan(IEntityType entityType, MicroContext context) => GetDeletePlan(GetPlans(entityType), context);

    private KeyedWritePlan GetUpdatePlan(EntityWritePlans plans, MicroContext context)
        => plans.Update ??= CreateUpdatePlan(plans, null, context);

    private KeyedWritePlan GetDeletePlan(EntityWritePlans plans, MicroContext context)
        => plans.Delete ??= CreateDeletePlan(plans, context);

    private KeyedWritePlan GetPartialUpdatePlan(EntityWritePlans plans, LambdaExpression properties, MicroContext context)
    {
        EnsureWritable(plans.EntityType, "updated");
        var selected = PartialUpdateSelector.Resolve(plans.EntityType, properties);
        var columns = plans.EntityType.ColumnProperties;
        var key = new StringBuilder();
        foreach (var property in selected)
        {
            key.Append(IndexOf(columns, property)).Append(',');
        }

        var cacheKey = key.ToString();
        if (plans.PartialUpdates.TryGetValue(cacheKey, out var plan))
        {
            return plan;
        }

        plan = CreateUpdatePlan(plans, selected, context);
        return plans.PartialUpdates.GetOrAdd(cacheKey, plan);
    }

    private KeyedWritePlan CreateUpdatePlan(EntityWritePlans plans, IReadOnlyList<IProperty>? selected, MicroContext context)
    {
        var entityType = plans.EntityType;
        EnsureWritable(entityType, "updated");
        var sql = services.Provider.SqlExpressionFactory;
        var parameters = new List<EntityParameter>();
        var setters = new List<ColumnValueSetter>();
        foreach (var property in selected ?? entityType.ColumnProperties.Where(IsUpdatable).ToArray())
        {
            setters.Add(new ColumnValueSetter(Column(property), AddParameter(parameters, property)));
        }

        // CON-2: SET Version = @v + 1 ... WHERE ... AND Version = @v; the entity is incremented only after success.
        var token = entityType.ConcurrencyToken;
        var versionCounter = token is { ConcurrencyTokenKind: ConcurrencyTokenKind.VersionCounter } ? token : null;
        SqlParameterExpression? tokenParameter = null;
        if (versionCounter is not null)
        {
            tokenParameter = AddParameter(parameters, versionCounter);
            var one = sql.Constant(versionCounter.ClrType == typeof(long) ? 1L : 1, versionCounter.ClrType, versionCounter.TypeMapping);
            setters.Add(new ColumnValueSetter(Column(versionCounter), sql.MakeBinary(SqlBinaryOperator.Add, tokenParameter, one)));
        }

        if (setters.Count == 0)
        {
            throw new InvalidOperationException(
                $"EF Micro: '{entityType.DisplayName}' has no columns that UpdateAsync can write: every column is part of the key or generated by the database.");
        }

        var filter = plans.GetFilter(WriteFilterTranslator, context);
        var predicate = KeyPredicate(entityType, parameters, tokenParameter, filter, out var key);
        var returning = entityType.ColumnProperties.Where(p => !p.IsPrimaryKey && IsStoreGeneratedOnUpdate(p)).ToArray();
        var command = new UpdateCommand(Table(entityType), setters, predicate, returning.Select(Column).ToArray(), entityType.Triggers.Count > 0) { Key = key };
        return CreateKeyedPlan("UPDATE", command, parameters, filter, returning, versionCounter);
    }

    private KeyedWritePlan CreateDeletePlan(EntityWritePlans plans, MicroContext context)
    {
        var entityType = plans.EntityType;
        EnsureWritable(entityType, "deleted");
        var parameters = new List<EntityParameter>();
        var filter = plans.GetFilter(WriteFilterTranslator, context);
        var predicate = KeyPredicate(entityType, parameters, null, filter, out _);
        var command = new DeleteCommand(Table(entityType), predicate, entityType.Triggers.Count > 0);
        return CreateKeyedPlan("DELETE", command, parameters, filter, [], null);
    }

    private KeyedWritePlan CreateKeyedPlan(
        string operation,
        SqlCommandExpression command,
        List<EntityParameter> parameters,
        WriteFilter? filter,
        IReadOnlyList<IProperty> returning,
        IProperty? versionCounter)
    {
        return new KeyedWritePlan(command, services.Provider, parameters)
        {
            Operation = operation,
            ParameterPrefix = ParameterPrefix,
            Filter = filter,
            Returning = returning,
            ReadsConvertedValues = returning.Any(p => p.TypeMapping.Converter is not null),
            VersionCounter = versionCounter,
            SelectsRowCount = returning.Count == 0 && services.Provider.UpdateSqlGenerator.SelectsRowCount(command),
            ReadsBackSeparately = returning.Count > 0 && services.Provider.UpdateSqlGenerator.ReadsBackSeparately(command),
        };
    }

    /// <summary>
    /// <c>key = @k [AND token = @t] [AND write filters]</c> (WRT-3, WRT-4, CON-1, CON-2, FLT-5), post-processed by the
    /// provider (SQL Server needs boolean columns in filters as search conditions).
    /// </summary>
    private SqlExpression KeyPredicate(
        IEntityType entityType,
        List<EntityParameter> parameters,
        SqlParameterExpression? versionCounterParameter,
        WriteFilter? filter,
        out ColumnValueSetter[] key)
    {
        var sql = services.Provider.SqlExpressionFactory;
        SqlExpression? predicate = null;
        key = entityType.PrimaryKey!.Properties.Select(p => new ColumnValueSetter(Column(p), AddParameter(parameters, p, nullable: false))).ToArray();
        foreach (var part in key)
        {
            predicate = sql.AndAlsoOptional(predicate, sql.Equal(part.Column, part.Value));
        }

        if (entityType.ConcurrencyToken is { } token)
        {
            var tokenParameter = versionCounterParameter ?? AddParameter(parameters, token);
            SqlExpression unchanged = sql.Equal(Column(token), tokenParameter);
            if (tokenParameter.IsNullable && !token.IsRowVersion)
            {
                // A token that has no value yet still matches while the row has none (a real row version is never NULL).
                unchanged = sql.OrElse(unchanged, sql.AndAlso(sql.IsNull(Column(token)), sql.IsNull(tokenParameter)));
            }

            predicate = sql.AndAlso(predicate!, unchanged);
        }

        if (filter is not null)
        {
            predicate = sql.AndAlso(predicate!, filter.Predicate);
        }

        var wrapper = new SelectExpression([], [Table(entityType)], predicate);
        return ((SelectExpression)services.Provider.PostProcess(wrapper)).Predicate!;
    }

    private static async Task ExecuteKeyedAsync(MicroContext context, IEntityType entityType, KeyedWritePlan plan, object entity, CancellationToken cancellationToken)
    {
        // Read every value before leasing a connection, so invalid entities fail without touching the database.
        var entityValues = new object?[plan.EntityParameters.Count];
        for (var i = 0; i < entityValues.Length; i++)
        {
            entityValues[i] = ReadValue(plan.EntityParameters[i].Property, entity);
        }

        Dictionary<string, object?>? filterValues = null;
        if (plan.Filter is not null)
        {
            filterValues = new Dictionary<string, object?>(StringComparer.Ordinal);
            plan.Filter.AddParameterValues(context, filterValues);
            plan.CopyCollections(filterValues);
        }

        var (sql, filterSql) = plan.GetSql(filterValues);

        await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);

        // In a transaction a savepoint undoes a failed write, so the transaction stays usable (TX-1, also on PostgreSQL).
        await using var savepoint = await lease.BeginStatementSavepointAsync(plan.ReadsBackSeparately, "UpdateAsync", cancellationToken).ConfigureAwait(false);
        await using var command = lease.CreateCommand(savepoint.Wrap(sql.CommandText, plan.ReadsConvertedValues), context.Options.Provider!.CommandTimeout);
        for (var i = 0; i < entityValues.Length; i++)
        {
            var parameter = plan.EntityParameters[i];
            command.Parameters.Add(parameter.Property.TypeMapping.CreateParameter(command, plan.ParameterPrefix + parameter.Name, entityValues[i], parameter.IsNullable));
        }

        if (filterValues is not null)
        {
            StatementPlan.AddParameters(command, filterSql, filterValues, plan.ParameterPrefix, context.Options.Provider!);
        }

        var generated = plan.Returning.Count == 0 ? [] : new object?[plan.Returning.Count];
        var scope = await CommandScope.StartAsync(context, command, new CommandInfo(plan.Operation, entityType.TableName), cancellationToken).ConfigureAwait(false);
        scope.Begin();
        int rows;
        try
        {
            if (plan.Returning.Count > 0)
            {
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                savepoint.Executed();
                rows = 0;
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows = 1;
                    for (var i = 0; i < generated.Length; i++)
                    {
                        generated[i] = plan.Returning[i].TypeMapping.ReadValue(reader, i);
                    }
                }
            }
            else if (plan.SelectsRowCount)
            {
                rows = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
            else
            {
                rows = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            savepoint.Fail(e);
            await scope.FailAsync(e).ConfigureAwait(false);
            if (lease.ExplainCommandError(e, plan.Operation == "DELETE" ? "DeleteAsync" : "UpdateAsync", cancellationToken) is { } explained)
            {
                throw explained;
            }

            if (Wrap(e, entityType, entity, plan.Operation == "DELETE" ? "deleting" : "updating", context.Options.IsSensitiveDataLoggingEnabled) is { } wrapped)
            {
                throw wrapped;
            }

            throw;
        }

        // A separate read-back without a row can also mean that a trigger removed the row after the update. The call then
        // reports a conflict, so the write must not stay.
        if (rows != 0 || !plan.ReadsBackSeparately)
        {
            await CommitAsync(
                    context,
                    savepoint,
                    entityType,
                    entity,
                    plan.Operation == "DELETE" ? "deleting" : "updating",
                    plan.Operation == "DELETE" ? "DeleteAsync" : "UpdateAsync",
                    cancellationToken)
                .ConfigureAwait(false);
        }

        lease.Complete();
        await scope.CompleteAsync(rows, cancellationToken).ConfigureAwait(false);
        if (rows < 0)
        {
            throw UnknownRowCount(entityType, plan.Operation == "DELETE" ? "DeleteAsync" : "UpdateAsync", entity);
        }

        if (rows == 0)
        {
            throw ConcurrencyFailure(entityType, plan, entity, context.Options.IsSensitiveDataLoggingEnabled);
        }

        WriteBack(plan.Returning, entity, generated, 0);
        if (plan.VersionCounter is { } versionCounter)
        {
            var current = versionCounter.Accessor.GetValue(entity);
            SetValue(versionCounter, entity, current is long l ? l + 1 : (object)((int)current! + 1));
        }
    }

    /// <summary>
    /// CON-3, FLT-5: the same message for a missing row, a changed token and a row outside a write filter, so the
    /// exception reveals nothing about rows the filter hides. Key values can be personal data (e.g. an e-mail key), so
    /// the message contains them only with sensitive data logging (W-12); they are always in
    /// <see cref="MicroUpdateException.KeyValues"/>.
    /// </summary>
    private static MicroConcurrencyException ConcurrencyFailure(IEntityType entityType, KeyedWritePlan plan, object entity, bool includeKeyValues)
    {
        var keyValues = KeyValues(entityType, entity);
        var verb = plan.Operation == "DELETE" ? "DeleteAsync" : "UpdateAsync";
        var reasons = new List<string> { "the row does not exist (it may have been deleted)" };
        if (entityType.ConcurrencyToken is { } token)
        {
            reasons.Add($"its concurrency token '{token.Name}' changed since the entity was read");
        }

        // Deliberately no mention of write filters: from the caller's side a row outside the filter simply does not
        // exist, and naming the filter would hint at rows (e.g. other tenants) the caller cannot see.

        var key = includeKeyValues ? $" with key ({FormatKey(entityType, keyValues)})" : string.Empty;
        var message = $"EF Micro: {verb} on '{entityType.DisplayName}'{key} affected 0 rows: "
                      + string.Join(", or ", reasons) + ". Reload the entity and retry.";
        return new MicroConcurrencyException(message, entityType.ClrType, keyValues);
    }

    /// <summary>
    /// W-3: the driver reported no row count (e.g. -1 under SQL Server's <c>SET NOCOUNT ON</c>), so a missing row or a
    /// concurrency conflict cannot be told from success. Never treated as success.
    /// </summary>
    private static MicroUpdateException UnknownRowCount(IEntityType entityType, string verb, object entity)
        => new(
            $"EF Micro: {verb} on '{entityType.DisplayName}' could not check its result: the database did not report the number of affected rows, "
            + "so a missing row or a concurrency conflict cannot be ruled out. The write may or may not have been applied.",
            entityType.ClrType,
            KeyValues(entityType, entity));

    // ------------------------------------------------------------------ helpers

    private EntityWritePlans GetPlans(Type clrType) => GetPlans(services.Model.GetEntityType(clrType));

    private EntityWritePlans GetPlans(IEntityType entityType) => _plans.GetOrAdd(entityType, static e => new EntityWritePlans(e));

    private string ParameterPrefix => field ??= services.Provider.CreateQuerySqlGenerator().ParameterPrefix;

    private static TableExpression Table(IEntityType entityType) => new(entityType.TableName, entityType.Schema, string.Empty);

    private static ColumnExpression Column(IProperty property)
        => new(property.ColumnName, string.Empty, property.ClrType, property.TypeMapping, IsNullableColumn(property));

    private static SqlParameterExpression CreateParameter(int index, IProperty property)
        => new("p" + index.ToString(CultureInfo.InvariantCulture), property.ClrType, property.TypeMapping, IsNullableColumn(property));

    private static SqlParameterExpression AddParameter(List<EntityParameter> parameters, IProperty property, bool? nullable = null)
    {
        var isNullable = nullable ?? IsNullableColumn(property);
        var parameter = new SqlParameterExpression("p" + parameters.Count.ToString(CultureInfo.InvariantCulture), property.ClrType, property.TypeMapping, isNullable);
        parameters.Add(new EntityParameter(parameter.Name, property, isNullable));
        return parameter;
    }

    /// <summary>A column can hold NULL when the property is nullable or sits inside an optional complex type (VAL-2).</summary>
    private static bool IsNullableColumn(IProperty property)
    {
        if (property.IsNullable)
        {
            return true;
        }

        foreach (var complex in property.ComplexPath)
        {
            if (complex.IsNullable)
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOf(IReadOnlyList<IProperty> list, IProperty property)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], property))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsStoreGeneratedOnInsert(IProperty property)
        => property.IsRowVersion || (property.ValueGenerated != ValueGenerated.Never && !property.IsClientGenerated);

    private static bool IsStoreGeneratedOnUpdate(IProperty property)
        => property.IsRowVersion || (property.ValueGenerated == ValueGenerated.OnAddOrUpdate && !property.IsClientGenerated);

    /// <summary>WRT-3: every mapped column except the key, store-generated columns and the concurrency token.</summary>
    private static bool IsUpdatable(IProperty property)
        => !property.IsPrimaryKey && !property.IsConcurrencyToken && !IsStoreGeneratedOnInsert(property);

    private static void EnsureWritable(IEntityType entityType, string verb)
    {
        if (entityType.IsKeyless)
        {
            throw new InvalidOperationException(
                $"EF Micro: '{entityType.DisplayName}' is keyless{(entityType.IsView ? " (mapped to a view)" : string.Empty)} and cannot be {verb}. Keyless entity types are read-only (MAP-8).");
        }
    }

    /// <summary>
    /// Reads a column value from the entity, walking complex properties. A null optional complex property yields NULL
    /// for all its columns (VAL-2); a null required one is an error.
    /// </summary>
    private static object? ReadValue(IProperty property, object entity)
    {
        var current = entity;
        var path = property.ComplexPath;
        for (var i = 0; i < path.Count; i++)
        {
            var complex = path[i];
            var next = complex.Accessor.GetValue(current);
            if (next is null)
            {
                if (!complex.IsNullable)
                {
                    throw new InvalidOperationException(
                        $"EF Micro: the required complex property '{complex.DeclaringType.DisplayName}.{complex.Name}' is null. Set it, or make it optional (nullable) to store NULL in all its columns (VAL-2).");
                }

                return null;
            }

            current = next;
        }

        return property.Accessor.GetValue(current);
    }

    /// <summary>
    /// Assigns new Guids to client-generated keys that are still empty (MAP-10), from the configured provider: version 7
    /// by default, SQL Server-ordered on SQL Server.
    /// </summary>
    private static void GenerateClientValues(MicroContext context, InsertPlan plan, object entity)
    {
        if (!plan.HasClientGeneratedValues)
        {
            return;
        }

        foreach (var property in plan.Values)
        {
            if (!property.IsClientGenerated || (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) != typeof(Guid))
            {
                continue;
            }

            var owner = entity;
            foreach (var complex in property.ComplexPath)
            {
                owner = complex.Accessor.GetValue(owner);
                if (owner is null)
                {
                    break;
                }

                if (owner.GetType().IsValueType)
                {
                    throw new InvalidOperationException(
                        $"EF Micro: '{property.DeclaringType.DisplayName}.{property.Name}' is client-generated inside a struct complex type, so the generated value cannot be stored. Assign it yourself or make the complex type a class.");
                }
            }

            if (owner is not null && IsEmptyGuid(property.Accessor.GetValue(owner)))
            {
                SetValue(property, owner, context.Options.Provider!.GenerateGuidKey());
            }
        }
    }

    private static bool IsEmptyGuid(object? value) => value is null || (value is Guid guid && guid == Guid.Empty);

    private static void WriteBack(IReadOnlyList<IProperty> properties, object entity, object?[] values, int row)
    {
        var start = row * properties.Count;
        for (var i = 0; i < properties.Count; i++)
        {
            SetValue(properties[i], entity, values[start + i]);
        }
    }

    private static void SetValue(IProperty property, object instance, object? value)
    {
        if (!property.Accessor.CanSet)
        {
            throw new InvalidOperationException(
                $"EF Micro: cannot write the value of '{property.DeclaringType.DisplayName}.{property.Name}' back to the entity because it has no setter or backing field. Add a setter (it may be private or init).");
        }

        property.Accessor.SetValue(instance, value);
    }

    private static object?[] KeyValues(IEntityType entityType, object? entity)
    {
        if (entity is null || entityType.PrimaryKey is not { } key)
        {
            return [];
        }

        var values = new object?[key.Properties.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = key.Properties[i].Accessor.GetValue(entity);
        }

        return values;
    }

    private static string FormatKey(IEntityType entityType, object?[] values)
    {
        var key = entityType.PrimaryKey!.Properties;
        var builder = new StringBuilder();
        for (var i = 0; i < key.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(key[i].Name).Append(" = ");
            builder.Append(values[i] switch
            {
                null => "NULL",
                string s => "'" + s + "'",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                var v => v.ToString(),
            });
        }

        return builder.ToString();
    }

    /// <summary>Commits a write. A constraint the database checks at the commit fails like any other error of the write.</summary>
    private static async ValueTask CommitAsync(
        MicroContext context,
        AtomicWrite write,
        IEntityType entityType,
        object? entity,
        string verb,
        string operation,
        CancellationToken cancellationToken)
    {
        try
        {
            await write.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (CommandCancellation.Explain(e, operation, context.Options.Provider!, cancellationToken) is { } canceled)
            {
                throw canceled;
            }

            if (Wrap(e, entityType, entity, verb, context.Options.IsSensitiveDataLoggingEnabled) is { } wrapped)
            {
                throw wrapped;
            }

            throw;
        }
    }

    /// <summary>Wraps provider errors in <see cref="MicroUpdateException"/> with the inner exception preserved.</summary>
    private static Exception? Wrap(
        Exception exception,
        IEntityType entityType,
        object? entity,
        string verb,
        bool includeProviderMessage,
        Func<DbException, string?>? hint = null,
        int? entityIndex = null)
    {
        var subject = entityIndex is { } index
            ? $"the '{entityType.DisplayName}' at index {index} of the range"
            : entity is null ? $"'{entityType.DisplayName}' entities" : $"a '{entityType.DisplayName}'";
        return WriteErrors.Wrap(
            exception,
            $"{verb} {subject} in '{entityType.TableName}'",
            entityType.ClrType,
            KeyValues(entityType, entity),
            includeProviderMessage,
            hint,
            entityIndex);
    }

    private static IReadOnlyList<object> Slice<TEntity>(IReadOnlyList<TEntity> list, int offset, int count)
        where TEntity : class
    {
        var slice = new object[count];
        for (var i = 0; i < count; i++)
        {
            slice[i] = list[offset + i];
        }

        return slice;
    }
}
