using System.Diagnostics.CodeAnalysis;
using System.Text;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Renders single-row write commands with read-back of generated values (WRT-1, WRT-3, WRT-4). Columns in write
/// predicates have an empty table alias and render unqualified. Providers override the read-back clauses.
/// </summary>
[Experimental("EFMICRO001")]
public abstract class UpdateSqlGenerator
{
    /// <summary>Creates the provider's query generator, used for identifiers and scalar expressions.</summary>
    protected abstract QuerySqlGenerator CreateQuerySqlGenerator();

    public virtual GeneratedSql Generate(InsertCommand command)
    {
        var context = new RenderContext(CreateQuerySqlGenerator());
        AppendInsert(context, command);
        return context.ToGeneratedSql();
    }

    public virtual GeneratedSql Generate(UpdateCommand command)
    {
        var context = new RenderContext(CreateQuerySqlGenerator());
        AppendUpdate(context, command);
        return context.ToGeneratedSql();
    }

    public virtual GeneratedSql Generate(DeleteCommand command)
    {
        var context = new RenderContext(CreateQuerySqlGenerator());
        AppendDelete(context, command);
        return context.ToGeneratedSql();
    }

    protected virtual void AppendInsert(RenderContext context, InsertCommand command)
    {
        var sql = context.Sql;
        sql.Append("INSERT INTO ").Append(context.Generator.DelimitIdentifier(command.Table.Name, command.Table.Schema));
        if (command.Values.Count > 0)
        {
            sql.Append(" (");
            AppendJoined(sql, command.Values, v => sql.Append(context.Generator.DelimitIdentifier(v.Column.Name)));
            sql.Append(')');
        }

        AppendInsertOutputClause(context, command);
        if (command.Values.Count > 0)
        {
            sql.Append('\n').Append("VALUES (");
            AppendJoined(sql, command.Values, v => context.Render(v.Value));
            sql.Append(')');
        }
        else
        {
            sql.Append('\n').Append("DEFAULT VALUES");
        }

        AppendInsertReturningClause(context, command);
        sql.Append(';');
        AppendInsertEpilogue(context, command);
    }

    protected virtual void AppendUpdate(RenderContext context, UpdateCommand command)
    {
        var sql = context.Sql;
        sql.Append("UPDATE ").Append(context.Generator.DelimitIdentifier(command.Table.Name, command.Table.Schema)).Append(" SET ");
        AppendJoined(sql, command.Setters, s =>
        {
            sql.Append(context.Generator.DelimitIdentifier(s.Column.Name)).Append(" = ");
            context.Render(s.Value);
        });
        AppendUpdateOutputClause(context, command);
        sql.Append('\n').Append("WHERE ");
        context.Render(command.Predicate);
        AppendUpdateReturningClause(context, command);
        sql.Append(';');
    }

    protected virtual void AppendDelete(RenderContext context, DeleteCommand command)
    {
        var sql = context.Sql;
        sql.Append("DELETE FROM ").Append(context.Generator.DelimitIdentifier(command.Table.Name, command.Table.Schema));
        sql.Append('\n').Append("WHERE ");
        context.Render(command.Predicate);
        sql.Append(';');
    }

    /// <summary>SQL Server: <c>OUTPUT INSERTED.…</c> between the column list and VALUES.</summary>
    protected virtual void AppendInsertOutputClause(RenderContext context, InsertCommand command)
    {
    }

    /// <summary>PostgreSQL: <c>RETURNING …</c> after VALUES.</summary>
    protected virtual void AppendInsertReturningClause(RenderContext context, InsertCommand command)
    {
    }

    /// <summary>Statements after the INSERT (SQL Server trigger-safe read-back, WRT-7).</summary>
    protected virtual void AppendInsertEpilogue(RenderContext context, InsertCommand command)
    {
    }

    protected virtual void AppendUpdateOutputClause(RenderContext context, UpdateCommand command)
    {
    }

    protected virtual void AppendUpdateReturningClause(RenderContext context, UpdateCommand command)
    {
    }

    protected static void AppendJoined<T>(StringBuilder sql, IReadOnlyList<T> items, Action<T> render, string separator = ", ")
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                sql.Append(separator);
            }

            render(items[i]);
        }
    }

    /// <summary>The state of one rendering: the text so far and the parameters referenced.</summary>
    protected sealed class RenderContext(QuerySqlGenerator generator)
    {
        private readonly List<SqlParameterExpression> _parameters = [];
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        public QuerySqlGenerator Generator { get; } = generator;

        public StringBuilder Sql { get; } = new();

        /// <summary>Appends a scalar expression rendered by the query generator and records its parameters.</summary>
        public void Render(SqlExpression expression)
        {
            var generated = Generator.Generate(expression);
            Sql.Append(generated.CommandText);
            foreach (var parameter in generated.Parameters)
            {
                if (_names.Add(parameter.Name))
                {
                    _parameters.Add(parameter);
                }
            }
        }

        public GeneratedSql ToGeneratedSql() => new(Sql.ToString(), _parameters.ToArray());
    }
}
