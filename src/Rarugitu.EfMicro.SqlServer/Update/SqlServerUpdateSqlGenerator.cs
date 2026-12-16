using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Query;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.SqlServer.Update;

/// <summary>
/// T-SQL writes. Generated values are read back with <c>OUTPUT INSERTED</c>; tables with triggers use
/// <c>OUTPUT … INTO</c> a table variable, because SQL Server forbids a plain OUTPUT clause on them (WRT-7).
/// </summary>
[Experimental("EFMICRO001")]
public class SqlServerUpdateSqlGenerator : UpdateSqlGenerator
{
    private const string InsertedTable = "@inserted0";

    protected override QuerySqlGenerator CreateQuerySqlGenerator() => new SqlServerQuerySqlGenerator();

    protected override void AppendInsert(RenderContext context, InsertCommand command)
    {
        if (command.HasTriggers && command.Returning.Count > 0)
        {
            var sql = context.Sql;
            sql.Append("DECLARE ").Append(InsertedTable).Append(" TABLE (");
            AppendJoined(sql, command.Returning, c => sql.Append(context.Generator.DelimitIdentifier(c.Name)).Append(' ').Append(TableVariableType(c)));
            sql.Append(");\n");
        }

        base.AppendInsert(context, command);
    }

    protected override void AppendInsertOutputClause(RenderContext context, InsertCommand command)
    {
        if (command.Returning.Count == 0)
        {
            return;
        }

        var sql = context.Sql;
        sql.Append('\n').Append("OUTPUT ");
        AppendJoined(sql, command.Returning, c => sql.Append("INSERTED.").Append(context.Generator.DelimitIdentifier(c.Name)));
        if (command.HasTriggers)
        {
            sql.Append('\n').Append("INTO ").Append(InsertedTable);
        }
    }

    protected override void AppendInsertEpilogue(RenderContext context, InsertCommand command)
    {
        if (!command.HasTriggers || command.Returning.Count == 0)
        {
            return;
        }

        var sql = context.Sql;
        sql.Append('\n').Append("SELECT ");
        AppendJoined(sql, command.Returning, c => sql.Append("[i].").Append(context.Generator.DelimitIdentifier(c.Name)));
        sql.Append(" FROM ").Append(InsertedTable).Append(" AS [i];");
    }

    protected override void AppendUpdateOutputClause(RenderContext context, UpdateCommand command)
    {
        if (command.Returning.Count == 0)
        {
            return;
        }

        var sql = context.Sql;
        sql.Append('\n').Append("OUTPUT ");
        AppendJoined(sql, command.Returning, c => sql.Append("INSERTED.").Append(context.Generator.DelimitIdentifier(c.Name)));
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
