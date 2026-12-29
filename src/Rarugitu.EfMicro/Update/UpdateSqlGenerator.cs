using System.Diagnostics.CodeAnalysis;
using System.Text;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Renders single-row write commands with read-back of generated values (WRT-1, WRT-3, WRT-4), and batches of inserts
/// (WRT-2). Columns in write predicates have an empty table alias and render unqualified, except in write filters, which
/// qualify them with the table's name. Providers override the read-back clauses. Stateless and thread-safe: every call creates its own <see cref="RenderContext"/>.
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

    /// <summary>
    /// Renders several single-row INSERTs as one batched command (WRT-2). Each statement reads back its own generated
    /// values as a separate result set, in statement order, so values map to rows by position.
    /// </summary>
    public virtual GeneratedSql GenerateBatch(IReadOnlyList<InsertCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var context = new RenderContext(CreateQuerySqlGenerator());
        for (var i = 0; i < commands.Count; i++)
        {
            if (i > 0)
            {
                context.Sql.Append('\n');
            }

            context.CommandIndex = i;
            AppendInsert(context, commands[i]);
        }

        return context.ToGeneratedSql();
    }

    /// <summary>
    /// Whether the rendered <paramref name="command"/> ends with a <c>SELECT</c> of the affected row count instead of
    /// relying on the ADO.NET rows-affected value (on SQL Server that value counts rows changed by triggers too and is -1
    /// under <c>SET NOCOUNT ON</c>, WRT-7). Only consulted for commands without read-back columns.
    /// </summary>
    public virtual bool SelectsRowCount(SqlCommandExpression command) => false;

    /// <summary>
    /// Whether the rendered <paramref name="command"/> reads the generated values back with a second statement (SQL Server
    /// tables with triggers, WRT-7). Such a command runs in a transaction, so no other writer can change the row between
    /// the two statements and have its row version taken for this write's.
    /// </summary>
    public virtual bool ReadsBackSeparately(SqlCommandExpression command) => false;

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

    /// <summary>
    /// Renders an UPDATE or DELETE for an execution with the given values of its write filter's parameters (QRY-9): the SQL
    /// of a collection parameter can depend on them (<see cref="QuerySqlGenerator.RequiresCollectionValues"/>).
    /// </summary>
    internal GeneratedSql Generate(SqlCommandExpression command, IReadOnlyDictionary<string, object?> parameterValues)
    {
        var context = new RenderContext(CreateQuerySqlGenerator()) { ParameterValues = parameterValues };
        if (command is UpdateCommand update)
        {
            AppendUpdate(context, update);
        }
        else
        {
            AppendDelete(context, (DeleteCommand)command);
        }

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
        private Dictionary<string, CollectionParameterSource>? _collectionParameters;

        public QuerySqlGenerator Generator { get; } = generator;

        /// <summary>The index of the statement being rendered within a batch (0 for single commands).</summary>
        public int CommandIndex { get; set; }

        public StringBuilder Sql { get; } = new();

        /// <summary>The parameter values of the execution being rendered, when the SQL depends on them.</summary>
        internal IReadOnlyDictionary<string, object?>? ParameterValues { get; init; }

        /// <summary>Appends a scalar expression rendered by the query generator and records its parameters.</summary>
        public void Render(SqlExpression expression)
        {
            Generator.OtherParameterCount = _parameters.Count;
            var generated = Generator.Generate(expression, ParameterValues);
            Sql.Append(generated.CommandText);
            foreach (var (name, source) in generated.CollectionParameters ?? new Dictionary<string, CollectionParameterSource>())
            {
                (_collectionParameters ??= new(StringComparer.Ordinal))[name] = source;
            }

            foreach (var parameter in generated.Parameters)
            {
                if (_names.Add(parameter.Name))
                {
                    _parameters.Add(parameter);
                }
            }
        }

        public GeneratedSql ToGeneratedSql() => new(Sql.ToString(), _parameters.ToArray()) { CollectionParameters = _collectionParameters };
    }
}
