using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Query;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.SqlServer.Update;

/// <summary>
/// T-SQL writes. Generated values are read back with <c>OUTPUT INSERTED</c>. Tables with triggers (WRT-7) cannot use a
/// plain OUTPUT clause, and OUTPUT returns the row as it was before AFTER triggers ran, so there a second statement
/// selects the values from the table by key; a key the database generates or rounds goes <c>OUTPUT … INTO</c> a table variable
/// first. Inserts, updates and deletes without read-back always select <c>@@ROWCOUNT</c> right after the statement: the
/// ADO.NET rows-affected value includes rows changed by triggers and is -1 under <c>SET NOCOUNT ON</c>, so it could hide
/// a concurrency conflict or a row a trigger did not insert.
/// </summary>
[Experimental("EFMICRO001")]
public class SqlServerUpdateSqlGenerator : UpdateSqlGenerator
{
    protected override QuerySqlGenerator CreateQuerySqlGenerator() => new SqlServerQuerySqlGenerator();

    public override bool SelectsRowCount(SqlCommandExpression command)
        => command switch
        {
            InsertCommand insert => insert.Returning.Count == 0,
            UpdateCommand update => update.Returning.Count == 0,
            DeleteCommand => true,
            _ => false,
        };

    public override bool ReadsBackSeparately(SqlCommandExpression command)
        => command switch
        {
            InsertCommand insert => insert.HasTriggers && insert.Returning.Count > 0,
            UpdateCommand update => update.HasTriggers && update.Returning.Count > 0,
            _ => false,
        };

    protected override void AppendInsert(RenderContext context, InsertCommand command)
    {
        if (!ReadsBackSeparately(command))
        {
            base.AppendInsert(context, command);
            if (SelectsRowCount(command))
            {
                AppendSelectRowCount(context);
            }

            return;
        }

        var outputKey = OutputKeyColumns(command);
        if (outputKey.Count > 0)
        {
            AppendDeclareTableVariable(context, TableVariable(context), outputKey);
        }

        base.AppendInsert(context, command);

        // Other key columns the caller assigned are compared with their parameter instead: a table variable's text column has the
        // database's collation, which the key column may not have.
        var assignedKey = command.Values.Where(v => command.KeyColumns.Any(k => k.Name == v.Column.Name) && outputKey.All(k => k.Name != v.Column.Name)).ToList();
        AppendSelectByKey(context, command.Table, command.Returning, assignedKey, outputKey);
    }

    protected override void AppendInsertOutputClause(RenderContext context, InsertCommand command)
    {
        if (!ReadsBackSeparately(command))
        {
            AppendOutput(context, command.Returning, null);
            return;
        }

        AppendOutput(context, OutputKeyColumns(command), TableVariable(context));
    }

    protected override void AppendUpdate(RenderContext context, UpdateCommand command)
    {
        base.AppendUpdate(context, command);
        if (ReadsBackSeparately(command))
        {
            AppendSelectByKey(context, command.Table, command.Returning, command.Key, []);
        }
        else if (SelectsRowCount(command))
        {
            AppendSelectRowCount(context);
        }
    }

    protected override void AppendUpdateOutputClause(RenderContext context, UpdateCommand command)
    {
        if (!ReadsBackSeparately(command))
        {
            AppendOutput(context, command.Returning, null);
        }
    }

    protected override void AppendDelete(RenderContext context, DeleteCommand command)
    {
        base.AppendDelete(context, command);
        if (SelectsRowCount(command))
        {
            AppendSelectRowCount(context);
        }
    }

    /// <summary>The statement's own row count (not the trigger rows or a NOCOUNT -1 that ADO.NET would report).</summary>
    private static void AppendSelectRowCount(RenderContext context) => context.Sql.Append('\n').Append("SELECT @@ROWCOUNT;");

    private static void AppendOutput(RenderContext context, IReadOnlyList<ColumnExpression> returning, string? intoTableVariable)
    {
        if (returning.Count == 0)
        {
            return;
        }

        var sql = context.Sql;
        sql.Append('\n').Append("OUTPUT ");
        AppendJoined(sql, returning, c => sql.Append("INSERTED.").Append(context.Generator.DelimitIdentifier(c.Name)));
        if (intoTableVariable is not null)
        {
            sql.Append('\n').Append("INTO ").Append(intoTableVariable);
        }
    }

    private static void AppendDeclareTableVariable(RenderContext context, string name, IReadOnlyList<ColumnExpression> columns)
    {
        var sql = context.Sql;
        sql.Append("DECLARE ").Append(name).Append(" TABLE (");
        AppendJoined(sql, columns, c => sql.Append(context.Generator.DelimitIdentifier(c.Name)).Append(' ').Append(TableVariableType(c)));
        sql.Append(");\n");
    }

    /// <summary>
    /// Selects the values from the written row, after its triggers ran. No row comes back when the statement wrote none
    /// or a trigger skipped it.
    /// </summary>
    private static void AppendSelectByKey(
        RenderContext context,
        TableExpression table,
        IReadOnlyList<ColumnExpression> columns,
        IReadOnlyList<ColumnValueSetter> assignedKey,
        IReadOnlyList<ColumnExpression> outputKey)
    {
        if (assignedKey.Count + outputKey.Count == 0)
        {
            throw new InvalidOperationException($"EF Micro: the generated values of '{table.Name}' cannot be read back without its key columns.");
        }

        var sql = context.Sql;
        sql.Append('\n').Append("SELECT ");
        AppendJoined(sql, columns, c => sql.Append("[t].").Append(context.Generator.DelimitIdentifier(c.Name)));
        sql.Append(" FROM ").Append(context.Generator.DelimitIdentifier(table.Name, table.Schema)).Append(" AS [t]");
        if (outputKey.Count > 0)
        {
            sql.Append(" INNER JOIN ").Append(TableVariable(context)).Append(" AS [i] ON ");
            AppendJoined(
                sql,
                outputKey,
                c =>
                {
                    var name = context.Generator.DelimitIdentifier(c.Name);
                    sql.Append("[t].").Append(name).Append(" = [i].").Append(name);
                },
                " AND ");
        }

        for (var i = 0; i < assignedKey.Count; i++)
        {
            var part = assignedKey[i];
            sql.Append(i == 0 ? " WHERE @@ROWCOUNT = 1 AND [t]." : " AND [t].").Append(context.Generator.DelimitIdentifier(part.Column.Name)).Append(" = ");
            context.Render(part.Value);
        }

        sql.Append(';');
    }

    /// <summary>
    /// The key columns whose value only the database knows: those it generates, and dates and times, which it rounds to the
    /// precision of the column (a parameter keeps 7 digits, so it would not find the row again).
    /// </summary>
    private static List<ColumnExpression> OutputKeyColumns(InsertCommand command)
        => command.KeyColumns.Where(k => IsRounded(k) || command.Values.All(v => v.Column.Name != k.Name)).ToList();

    private static bool IsRounded(ColumnExpression column)
        => column.TypeMapping?.ProviderClrType is { } type
           && (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeOnly) || type == typeof(TimeSpan));

    private static string TableVariable(RenderContext context) => "@inserted" + context.CommandIndex;

    private static string TableVariableType(ColumnExpression column)
        => column.TypeMapping?.StoreType ?? throw new InvalidOperationException($"EF Micro: the column '{column.Name}' has no type mapping.");
}
