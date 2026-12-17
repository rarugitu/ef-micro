using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Query;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.SqlServer.Update;

/// <summary>
/// T-SQL writes. Generated values are read back with <c>OUTPUT INSERTED</c>. Tables with triggers (WRT-7) cannot use a
/// plain OUTPUT clause, so the values go <c>OUTPUT … INTO</c> a table variable and are selected from it. Inserts, updates
/// and deletes without read-back always select <c>@@ROWCOUNT</c> right after the statement: the ADO.NET rows-affected
/// value includes rows changed by triggers and is -1 under <c>SET NOCOUNT ON</c>, so it could hide a concurrency
/// conflict or a row a trigger did not insert.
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

    protected override void AppendInsert(RenderContext context, InsertCommand command)
    {
        var tableVariable = command.HasTriggers && command.Returning.Count > 0 ? "@inserted" + context.CommandIndex : null;
        if (tableVariable is not null)
        {
            AppendDeclareTableVariable(context, tableVariable, command.Returning);
        }

        base.AppendInsert(context, command);
        if (tableVariable is not null)
        {
            AppendSelectFromTableVariable(context, tableVariable, command.Returning);
        }
        else if (SelectsRowCount(command))
        {
            AppendSelectRowCount(context);
        }
    }

    protected override void AppendInsertOutputClause(RenderContext context, InsertCommand command)
        => AppendOutput(context, command.Returning, command.HasTriggers ? "@inserted" + context.CommandIndex : null);

    protected override void AppendUpdate(RenderContext context, UpdateCommand command)
    {
        var tableVariable = command.HasTriggers && command.Returning.Count > 0 ? "@updated" + context.CommandIndex : null;
        if (tableVariable is not null)
        {
            AppendDeclareTableVariable(context, tableVariable, command.Returning);
        }

        base.AppendUpdate(context, command);
        if (tableVariable is not null)
        {
            AppendSelectFromTableVariable(context, tableVariable, command.Returning);
        }
        else if (SelectsRowCount(command))
        {
            AppendSelectRowCount(context);
        }
    }

    protected override void AppendUpdateOutputClause(RenderContext context, UpdateCommand command)
        => AppendOutput(context, command.Returning, command.HasTriggers ? "@updated" + context.CommandIndex : null);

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

    private static void AppendSelectFromTableVariable(RenderContext context, string name, IReadOnlyList<ColumnExpression> columns)
    {
        var sql = context.Sql;
        sql.Append('\n').Append("SELECT ");
        AppendJoined(sql, columns, c => sql.Append("[t].").Append(context.Generator.DelimitIdentifier(c.Name)));
        sql.Append(" FROM ").Append(name).Append(" AS [t];");
    }

    /// <summary>rowversion cannot be a table variable column type; it is read back as binary(8).</summary>
    private static string TableVariableType(ColumnExpression column)
        => column.TypeMapping?.StoreType switch
        {
            null => throw new InvalidOperationException($"EF Micro: the column '{column.Name}' has no type mapping."),
            "rowversion" or "timestamp" => "binary(8)",
            var storeType => storeType,
        };
}
