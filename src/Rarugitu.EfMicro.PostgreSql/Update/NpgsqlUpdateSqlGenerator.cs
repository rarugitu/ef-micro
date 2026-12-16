using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.PostgreSql.Query;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.PostgreSql.Update;

/// <summary>PostgreSQL writes: generated values are read back with <c>RETURNING</c> (also with triggers).</summary>
[Experimental("EFMICRO001")]
public class NpgsqlUpdateSqlGenerator : UpdateSqlGenerator
{
    protected override QuerySqlGenerator CreateQuerySqlGenerator() => new NpgsqlQuerySqlGenerator();

    protected override void AppendInsertReturningClause(RenderContext context, InsertCommand command) => AppendReturning(context, command.Returning);

    protected override void AppendUpdateReturningClause(RenderContext context, UpdateCommand command) => AppendReturning(context, command.Returning);

    private static void AppendReturning(RenderContext context, IReadOnlyList<ColumnExpression> returning)
    {
        if (returning.Count == 0)
        {
            return;
        }

        var sql = context.Sql;
        sql.Append('\n').Append("RETURNING ");
        AppendJoined(sql, returning, c => sql.Append(context.Generator.DelimitIdentifier(c.Name)));
    }
}
