using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>ExecuteDelete/ExecuteUpdate (WRT-5): a translatable entity query turned into a set-based command.</summary>
internal sealed partial class QueryTranslator
{
    public SqlCommandExpression TranslateWrite(Expression command) => TranslateWrite(command, out _);

    /// <summary>Translates an ExecuteDelete/ExecuteUpdate; <paramref name="entityType"/> is the entity type written.</summary>
    public SqlCommandExpression TranslateWrite(Expression command, out IEntityType entityType)
    {
        var (queryExpression, setters) = command switch
        {
            ExecuteDeleteExpression delete => (delete.Query, (IReadOnlyList<UpdateSetter>?)null),
            ExecuteUpdateExpression update => (update.Query, update.Setters),
            _ => throw new InvalidOperationException("EF Micro: unknown write command."),
        };

        var operation = setters is null ? "ExecuteDelete" : "ExecuteUpdate";
        var query = TranslateSequence(queryExpression);
        if (query.Cardinality != ResultCardinality.Enumerable || query.Projection is not EntityBinding entity)
        {
            throw TranslationErrors.Untranslatable(
                queryExpression,
                $"{operation} needs a query returning entities of one type.",
                $"Apply {operation} to a query such as db.Orders.Where(...), before any Select.");
        }

        entityType = entity.EntityType;
        if (entityType.IsKeyless)
        {
            // MAP-8: keyless entity types are read-only, for set-based writes as for entity writes (W-10).
            throw new InvalidOperationException(
                $"EF Micro: '{entityType.DisplayName}' is keyless{(entityType.IsView ? " (mapped to a view)" : string.Empty)} and cannot be {(setters is null ? "deleted" : "updated")} with {operation}. "
                + "Keyless entity types are read-only (MAP-8).");
        }

        if (entityType.IsView)
        {
            throw TranslationErrors.Untranslatable(queryExpression, $"{operation} cannot target the view '{entityType.TableName}'.");
        }

        // Setters are translated first: values may join navigations.
        var translatedSetters = new List<(ColumnExpression Column, SqlExpression Value)>();
        foreach (var setter in setters ?? [])
        {
            var target = Resolve(Bind(setter.Property, entity));
            if (target is not ScalarBinding { Sql: ColumnExpression column } || !IsOwnColumn(entity, column))
            {
                throw TranslationErrors.Untranslatable(
                    setter.Property,
                    "SetProperty must select a mapped property (or complex type member) of the updated entity.",
                    "Use SetProperty(o => o.Total, value) or SetProperty(c => c.Address.City, value).");
            }

            var valueExpression = setter.Value is LambdaExpression lambda ? Bind(lambda, entity) : setter.Value;
            var value = TranslateSql(valueExpression);
            if (IsBooleanType(value.Type) && value.TypeMapping is { Converter: null } && column.TypeMapping is { } columnMapping && IsConvertedBoolean(columnMapping))
            {
                // M-12: a condition (!c.Active, c.Count > 5) stored into a boolean kept as e.g. 0/1 is written as the
                // converted true/false, not as a SQL boolean the column's type does not accept. Only a bool? can be null.
                var (@true, @false) = (new SqlConstantExpression(true, typeof(bool), columnMapping), new SqlConstantExpression(false, typeof(bool), columnMapping));
                value = value.Type == typeof(bool)
                    ? Sql.Case([new CaseWhenClause(value, @true)], @false)
                    : Sql.Case([new CaseWhenClause(value, @true), new CaseWhenClause(Sql.Not(value), @false)], null);
            }
            else
            {
                value = AsValue(value);
            }

            value = Sql.ApplyTypeMapping(value, column.TypeMapping)!;
            if (value.TypeMapping is { Converter: not null } valueMapping && (column.TypeMapping?.Converter is null || !SameKindOfStore(valueMapping, column.TypeMapping)))
            {
                throw TranslationErrors.Untranslatable(setter.Value, "the value has a different value conversion than the property.");
            }

            translatedSetters.Add((column, value));
        }

        // CON-2 (W-7): an application-managed version counter is incremented like UpdateAsync does, unless a setter sets
        // it explicitly, so an UpdateAsync of an entity read before this statement fails with a concurrency conflict.
        if (setters is not null
            && entityType.ConcurrencyToken is { ConcurrencyTokenKind: ConcurrencyTokenKind.VersionCounter } counter
            && entity.Columns[counter] is ColumnExpression counterColumn
            && !translatedSetters.Any(s => s.Column.Name == counterColumn.Name && s.Column.TableAlias == counterColumn.TableAlias))
        {
            var one = Sql.Constant(counter.ClrType == typeof(long) ? 1L : 1, counter.ClrType, counter.TypeMapping);
            translatedSetters.Add((counterColumn, Sql.MakeBinary(SqlBinaryOperator.Add, counterColumn, one)));
        }

        // TagWith (QRY-12): the tags travel on the command's source and are rendered before the statement (W-9).
        IReadOnlyList<string> tags = _context.Tags.ToArray();
        var select = query.Select;
        var simple = select.Tables.Count >= 1 && select.Tables[0] is TableExpression first && first.Name == entityType.TableName
                     && IsOwnTable(entity, first.Alias!)
                     && select.Tables.Skip(1).All(t => t is JoinExpression { JoinType: JoinType.Inner or JoinType.Cross })
                     && select.Limit is null && select.Offset is null && !select.IsDistinct && select.GroupBy.Count == 0;
        if (simple)
        {
            var target = (TableExpression)select.Tables[0];
            var source = select.WithProjections([]).WithOrderings([]).WithTags(tags);
            return setters is null
                ? new DeleteFromQueryCommand(target, source)
                : new UpdateFromQueryCommand(target, source, translatedSetters.Select(s => new ColumnValueSetter(s.Column, s.Value)).ToList());
        }

        // Anything else (paging, DISTINCT, outer joins): target the table again and match its keys in a subquery.
        var key = entityType.PrimaryKey!;

        var alias = _context.CreateTableAlias(entityType.ClrType.Name);
        var table = new TableExpression(entityType.TableName, entityType.Schema, alias);
        var ownAlias = ((ColumnExpression)entity.Columns[key.Properties[0]]).TableAlias;

        // In a derived table (after paging a join) the entity's columns can have generated names: a second Id is Id0.
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (property, sql) in entity.Columns)
        {
            if (sql is ColumnExpression column)
            {
                names[column.Name] = property.ColumnName;
            }
        }

        var remapper = new AliasRemapper(ownAlias, alias, names);
        var rebased = new List<ColumnValueSetter>();
        foreach (var (column, value) in translatedSetters)
        {
            var valueTables = new AliasCollector();
            valueTables.Visit(value);
            if (valueTables.Aliases.Any(a => a != ownAlias))
            {
                throw TranslationErrors.Untranslatable(
                    command,
                    $"{operation} values can read other tables (navigations, joins) only when the query uses Where and inner joins, but this query uses {DescribeNonSimpleQuery(select, entity, entityType)}.",
                    "Use values computed from the updated row or parameters only, or rewrite the query with Where and inner joins (for example an explicit Join instead of an optional navigation).");
            }

            rebased.Add(new ColumnValueSetter((ColumnExpression)remapper.Visit(column)!, remapper.Visit(value)!));
        }

        SqlExpression predicate;
        var keyColumns = key.Properties.Select(p => entity.Columns[p]).ToList();
        if (keyColumns.Count == 1)
        {
            var subquery = select.WithProjections([new ProjectionExpression(keyColumns[0], string.Empty)]).WithTags([]).WithAlias(null);
            if (subquery.Limit is null && subquery.Offset is null)
            {
                subquery = subquery.WithOrderings([]);
            }

            predicate = Sql.In(new ColumnExpression(key.Properties[0].ColumnName, alias, keyColumns[0].Type, keyColumns[0].TypeMapping, false), subquery);
        }
        else
        {
            var pushed = select.Limit is not null || select.Offset is not null || select.IsDistinct ? Pushdown(query, keepOrderings: false) : query;
            var pushedEntity = (EntityBinding)pushed.Projection;
            SqlExpression? match = null;
            foreach (var property in key.Properties)
            {
                match = Sql.AndAlsoOptional(match, Sql.Equal(pushedEntity.Columns[property], remapper.Visit(entity.Columns[property])!));
            }

            var subquery = pushed.Select.WithPredicate(Sql.AndAlsoOptional(pushed.Select.Predicate, match)).WithProjections([]).WithOrderings([]).WithTags([]).WithAlias(null);
            predicate = Sql.Exists(subquery);
        }

        var targetSource = new SelectExpression([], [table], predicate).WithTags(tags);
        return setters is null ? new DeleteFromQueryCommand(table, targetSource) : new UpdateFromQueryCommand(table, targetSource, rebased);
    }

    /// <summary>Why a write query is not "simple" (only Where and inner joins on the target table), for error messages.</summary>
    private static string DescribeNonSimpleQuery(SelectExpression select, EntityBinding entity, IEntityType entityType)
    {
        var reasons = new List<string>();
        if (select.Limit is not null || select.Offset is not null)
        {
            reasons.Add("paging (Skip/Take)");
        }

        if (select.IsDistinct)
        {
            reasons.Add("DISTINCT");
        }

        if (select.GroupBy.Count > 0)
        {
            reasons.Add("GROUP BY");
        }

        if (select.Tables.Skip(1).Any(t => t is JoinExpression { JoinType: not (JoinType.Inner or JoinType.Cross) }))
        {
            reasons.Add("an outer or lateral join (e.g. LEFT JOIN for an optional navigation)");
        }

        if (select.Tables.Count == 0 || select.Tables[0] is not TableExpression first || first.Name != entityType.TableName || !IsOwnTable(entity, first.Alias!))
        {
            reasons.Add($"a source other than the '{entityType.TableName}' table itself");
        }

        return reasons.Count == 0 ? "a shape that needs a key subquery" : string.Join(" and ", reasons);
    }

    private static bool IsOwnColumn(EntityBinding entity, ColumnExpression column)
        => entity.Columns.Values.OfType<ColumnExpression>().Any(c => c.TableAlias == column.TableAlias && c.Name == column.Name)
           && entity.EntityType.PrimaryKey?.Properties.FirstOrDefault() is { } p && ((ColumnExpression)entity.Columns[p]).TableAlias == column.TableAlias;

    /// <summary>
    /// Whether a stored value of one mapping can be written to a column of the other: the same type, or two numbers (an enum
    /// stored as an integer and as a bigint). An enum's number is not its name.
    /// </summary>
    private static bool SameKindOfStore(Storage.TypeMapping a, Storage.TypeMapping b)
        => a.ProviderClrType == b.ProviderClrType
           || (Metadata.Conventions.BuiltInConverterFactory.IsNumeric(a.ProviderClrType) && Metadata.Conventions.BuiltInConverterFactory.IsNumeric(b.ProviderClrType));

    private static bool IsOwnTable(EntityBinding entity, string alias)
        => entity.Columns.Values.All(c => c is ColumnExpression column && column.TableAlias == alias);

    /// <summary>Reads the columns of a query from the entity's own table: <paramref name="names"/> maps the query's names to the table's.</summary>
    private sealed class AliasRemapper(string from, string to, Dictionary<string, string> names) : SqlExpressionVisitor
    {
        protected internal override SqlExpression VisitColumn(ColumnExpression node)
            => node.TableAlias == from
                ? new ColumnExpression(names.GetValueOrDefault(node.Name, node.Name), to, node.Type, node.TypeMapping, node.IsNullable)
                : node;
    }

    private sealed class AliasCollector : SqlExpressionVisitor
    {
        public HashSet<string> Aliases { get; } = new(StringComparer.Ordinal);

        protected internal override SqlExpression VisitColumn(ColumnExpression node)
        {
            Aliases.Add(node.TableAlias);
            return node;
        }
    }
}

/// <summary>The query of an ExecuteDelete, as a node of the parameterized expression (so plans are cached, QRY-10).</summary>
internal sealed class ExecuteDeleteExpression(Expression query) : Expression
{
    public Expression Query { get; } = query;

    public override Type Type => typeof(int);

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override bool CanReduce => false;

    protected override Expression VisitChildren(ExpressionVisitor visitor)
    {
        var query = visitor.Visit(Query);
        return ReferenceEquals(query, Query) ? this : new ExecuteDeleteExpression(query);
    }

    public override bool Equals(object? obj) => obj is ExecuteDeleteExpression other && ExpressionEqualityComparer.Instance.Equals(Query, other.Query);

    public override int GetHashCode() => HashCode.Combine(1, ExpressionEqualityComparer.Instance.GetHashCode(Query));

    public override string ToString() => $"{ExpressionPrinter.Print(Query, int.MaxValue)}.ExecuteDelete()";
}

/// <summary>The query and setters of an ExecuteUpdate (setter values become parameters during extraction).</summary>
internal sealed class ExecuteUpdateExpression(Expression query, IReadOnlyList<UpdateSetter> setters) : Expression
{
    public Expression Query { get; } = query;

    public IReadOnlyList<UpdateSetter> Setters { get; } = setters;

    public override Type Type => typeof(int);

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override bool CanReduce => false;

    protected override Expression VisitChildren(ExpressionVisitor visitor)
    {
        var query = visitor.Visit(Query);
        var changed = !ReferenceEquals(query, Query);
        var setters = new UpdateSetter[Setters.Count];
        for (var i = 0; i < setters.Length; i++)
        {
            var property = (LambdaExpression)visitor.Visit(Setters[i].Property);
            var value = visitor.Visit(Setters[i].Value);
            changed |= !ReferenceEquals(property, Setters[i].Property) || !ReferenceEquals(value, Setters[i].Value);
            setters[i] = new UpdateSetter(property, value);
        }

        return changed ? new ExecuteUpdateExpression(query, setters) : this;
    }

    public override bool Equals(object? obj)
    {
        if (obj is not ExecuteUpdateExpression other || other.Setters.Count != Setters.Count
            || !ExpressionEqualityComparer.Instance.Equals(Query, other.Query))
        {
            return false;
        }

        for (var i = 0; i < Setters.Count; i++)
        {
            if (!ExpressionEqualityComparer.Instance.Equals(Setters[i].Property, other.Setters[i].Property)
                || !ExpressionEqualityComparer.Instance.Equals(Setters[i].Value, other.Setters[i].Value))
            {
                return false;
            }
        }

        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ExpressionEqualityComparer.Instance.GetHashCode(Query));
        foreach (var setter in Setters)
        {
            hash.Add(ExpressionEqualityComparer.Instance.GetHashCode(setter.Property));
            hash.Add(ExpressionEqualityComparer.Instance.GetHashCode(setter.Value));
        }

        return hash.ToHashCode();
    }

    public override string ToString() => $"{ExpressionPrinter.Print(Query, int.MaxValue)}.ExecuteUpdate({Setters.Count} setters)";
}
