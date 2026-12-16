using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>SQL text and the parameters it references, in order of first use.</summary>
[Experimental("EFMICRO001")]
public sealed class GeneratedSql(string commandText, IReadOnlyList<SqlParameterExpression> parameters)
{
    public string CommandText { get; } = commandText;

    public IReadOnlyList<SqlParameterExpression> Parameters { get; } = parameters;

    public override string ToString() => CommandText;
}

/// <summary>
/// Renders a <see cref="SelectExpression"/> (or an ExecuteUpdate/ExecuteDelete command) to SQL text. The base class
/// renders the common ANSI subset; providers override identifier quoting, paging, parameter prefix and other dialect bits.
/// Not thread-safe: create one per rendering (<c>DatabaseProvider.CreateQuerySqlGenerator</c>).
/// </summary>
[Experimental("EFMICRO001")]
public class QuerySqlGenerator : SqlExpressionVisitor
{
    private readonly StringBuilder _sql = new();
    private readonly List<SqlParameterExpression> _parameters = [];
    private readonly HashSet<string> _parameterNames = new(StringComparer.Ordinal);
    private int _indent;
    private int _selectDepth;

    /// <summary>The prefix of parameter names in SQL text.</summary>
    public virtual string ParameterPrefix => "@";

    protected StringBuilder Sql => _sql;

    /// <summary>Renders <paramref name="node"/>.</summary>
    public virtual GeneratedSql Generate(SqlExpression node)
    {
        _sql.Clear();
        _parameters.Clear();
        _parameterNames.Clear();
        _indent = 0;
        _selectDepth = 0;
        Visit(node);
        return new GeneratedSql(_sql.ToString(), _parameters.ToArray());
    }

    /// <summary>Quotes an identifier. The default uses ANSI double quotes.</summary>
    public virtual string DelimitIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Quotes a possibly schema-qualified name.</summary>
    public virtual string DelimitIdentifier(string name, string? schema)
        => schema is null ? DelimitIdentifier(name) : DelimitIdentifier(schema) + "." + DelimitIdentifier(name);

    /// <summary>Renders a parameter declaration for <c>ToQueryString</c> (QRY-11). The default is a SQL comment.</summary>
    public virtual string GenerateParameterDeclaration(SqlParameterExpression parameter, object? value)
        => $"-- {ParameterPrefix}{parameter.Name}='{FormatParameterValue(parameter, value)}'";

    protected static string FormatParameterValue(SqlParameterExpression parameter, object? value)
    {
        var providerValue = parameter.TypeMapping?.ToProviderValue(value) ?? value;
        return providerValue switch
        {
            null => "NULL",
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => providerValue.ToString() ?? string.Empty,
        };
    }

    // ------------------------------------------------------------------ helpers

    protected void Append(string text) => _sql.Append(text);

    protected void AppendLine()
    {
        _sql.Append('\n');
        _sql.Append(' ', _indent * 4);
    }

    protected void Indent() => _indent++;

    protected void Unindent() => _indent--;

    protected void AppendList<T>(IReadOnlyList<T> items, Action<T> render, string separator = ", ")
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                Append(separator);
            }

            render(items[i]);
        }
    }

    /// <summary>Whether a SELECT is currently being rendered as a nested query.</summary>
    protected bool IsNested => _selectDepth > 1;

    // ------------------------------------------------------------------ select

    protected internal override SqlExpression VisitSelect(SelectExpression node)
    {
        _selectDepth++;
        var nestedAsSource = node.Alias is not null && _selectDepth > 1;
        if (nestedAsSource)
        {
            Append("(");
            Indent();
            AppendLine();
        }

        if (_selectDepth == 1)
        {
            GenerateTags(node);
        }

        Append("SELECT ");
        if (node.IsDistinct)
        {
            Append("DISTINCT ");
        }

        GenerateTop(node);
        GenerateProjections(node);

        if (node.Tables.Count > 0)
        {
            AppendLine();
            Append("FROM ");
            for (var i = 0; i < node.Tables.Count; i++)
            {
                var table = node.Tables[i];
                if (i > 0)
                {
                    if (table is JoinExpression)
                    {
                        AppendLine();
                    }
                    else
                    {
                        Append(", ");
                    }
                }

                Visit(table);
            }
        }

        if (node.Predicate is not null)
        {
            AppendLine();
            Append("WHERE ");
            Visit(node.Predicate);
        }

        if (node.GroupBy.Count > 0)
        {
            AppendLine();
            Append("GROUP BY ");
            AppendList(node.GroupBy, e => Visit(e));
        }

        if (node.Having is not null)
        {
            AppendLine();
            Append("HAVING ");
            Visit(node.Having);
        }

        GenerateOrderings(node);
        GenerateLimitOffset(node);

        if (nestedAsSource)
        {
            Unindent();
            AppendLine();
            Append(") AS ");
            Append(DelimitIdentifier(node.Alias!));
        }

        _selectDepth--;
        return node;
    }

    protected virtual void GenerateTags(SelectExpression node)
    {
        foreach (var tag in node.Tags)
        {
            foreach (var line in tag.Split('\n'))
            {
                Append("-- ");
                Append(line.TrimEnd('\r'));
                Append("\n");
            }
        }

        if (node.Tags.Count > 0)
        {
            Append("\n");
        }
    }

    protected virtual void GenerateProjections(SelectExpression node)
    {
        if (node.Projections.Count == 0)
        {
            Append("1");
            return;
        }

        AppendList(node.Projections, p => Visit(p));
    }

    /// <summary>SQL Server renders <c>TOP(n)</c> here.</summary>
    protected virtual void GenerateTop(SelectExpression node)
    {
    }

    protected virtual void GenerateOrderings(SelectExpression node)
    {
        if (node.Orderings.Count == 0)
        {
            return;
        }

        AppendLine();
        Append("ORDER BY ");
        AppendList(node.Orderings, o => Visit(o));
    }

    /// <summary>Renders paging. The default is <c>LIMIT … OFFSET …</c>.</summary>
    protected virtual void GenerateLimitOffset(SelectExpression node)
    {
        if (node.Limit is null && node.Offset is null)
        {
            return;
        }

        AppendLine();
        if (node.Limit is not null)
        {
            Append("LIMIT ");
            Visit(node.Limit);
        }

        if (node.Offset is not null)
        {
            if (node.Limit is not null)
            {
                Append(" ");
            }

            Append("OFFSET ");
            Visit(node.Offset);
        }
    }

    protected internal override SqlExpression VisitProjection(ProjectionExpression node)
    {
        Visit(node.Expression);
        // An empty alias means "no alias" (single scalar results such as COUNT(*)).
        if (node.Alias.Length > 0 && (node.Expression is not ColumnExpression column || column.Name != node.Alias))
        {
            Append(" AS ");
            Append(DelimitIdentifier(node.Alias));
        }

        return node;
    }

    protected internal override SqlExpression VisitOrdering(OrderingExpression node)
    {
        if (node.Expression is SqlConstantExpression or SqlParameterExpression)
        {
            Append("(SELECT 1)");
        }
        else
        {
            Visit(node.Expression);
        }

        if (!node.IsAscending)
        {
            Append(" DESC");
        }

        return node;
    }

    // ------------------------------------------------------------------ tables

    protected internal override SqlExpression VisitTable(TableExpression node)
    {
        Append(DelimitIdentifier(node.Name, node.Schema));
        Append(" AS ");
        Append(DelimitIdentifier(node.Alias!));
        return node;
    }

    protected internal override SqlExpression VisitJoin(JoinExpression node)
    {
        switch (node.JoinType)
        {
            case JoinType.Inner:
                Append("INNER JOIN ");
                break;
            case JoinType.Left:
                Append("LEFT JOIN ");
                break;
            case JoinType.Cross:
                Append("CROSS JOIN ");
                break;
            default:
                GenerateApply(node);
                return node;
        }

        Visit(node.Table);
        if (node.JoinPredicate is not null)
        {
            Append(" ON ");
            Visit(node.JoinPredicate);
        }

        return node;
    }

    /// <summary>Renders CROSS/OUTER APPLY. The default is the SQL Server syntax.</summary>
    protected virtual void GenerateApply(JoinExpression node)
    {
        Append(node.JoinType == JoinType.CrossApply ? "CROSS APPLY " : "OUTER APPLY ");
        Visit(node.Table);
    }

    protected internal override SqlExpression VisitSetOperation(SetOperationExpression node)
    {
        Append("(");
        Indent();
        AppendLine();
        GenerateSetOperand(node.Source1);
        AppendLine();
        Append(node.OperationType switch
        {
            SetOperationType.Union => "UNION",
            SetOperationType.Concat => "UNION ALL",
            SetOperationType.Intersect => "INTERSECT",
            _ => "EXCEPT",
        });
        AppendLine();
        GenerateSetOperand(node.Source2);
        Unindent();
        AppendLine();
        Append(") AS ");
        Append(DelimitIdentifier(node.Alias!));
        return node;
    }

    protected virtual void GenerateSetOperand(SelectExpression operand) => Visit(operand.WithAlias(null));

    // ------------------------------------------------------------------ scalars

    protected internal override SqlExpression VisitColumn(ColumnExpression node)
    {
        // An empty alias renders an unqualified column (used by single-table write commands).
        if (node.TableAlias.Length > 0)
        {
            Append(DelimitIdentifier(node.TableAlias));
            Append(".");
        }

        Append(DelimitIdentifier(node.Name));
        return node;
    }

    protected internal override SqlExpression VisitParameter(SqlParameterExpression node)
    {
        if (_parameterNames.Add(node.Name))
        {
            _parameters.Add(node);
        }

        Append(ParameterPrefix);
        Append(node.Name);
        return node;
    }

    protected internal override SqlExpression VisitConstant(SqlConstantExpression node)
    {
        if (node.TypeMapping is null)
        {
            throw new InvalidOperationException($"EF Micro: the constant '{node.Value}' has no type mapping. This is a bug in the query translator.");
        }

        Append(node.TypeMapping.GenerateSqlLiteral(node.Value));
        return node;
    }

    protected internal override SqlExpression VisitFragment(SqlFragmentExpression node)
    {
        Append(node.Sql);
        return node;
    }

    protected internal override SqlExpression VisitBinary(SqlBinaryExpression node)
    {
        var precedence = GetPrecedence(node);
        GenerateOperand(node.Left, precedence, isRight: false, node);
        Append(" ");
        Append(GetOperator(node));
        Append(" ");
        GenerateOperand(node.Right, precedence, isRight: true, node);
        return node;
    }

    private void GenerateOperand(SqlExpression operand, int parentPrecedence, bool isRight, SqlBinaryExpression parent)
    {
        var precedence = GetPrecedence(operand);
        var needsParentheses = precedence < parentPrecedence
                               || (precedence == parentPrecedence && isRight && !IsAssociative(parent.OperatorType))
                               || (operand is SqlBinaryExpression child && IsLogical(child.OperatorType) && IsLogical(parent.OperatorType) && child.OperatorType != parent.OperatorType);
        if (needsParentheses)
        {
            Append("(");
            Visit(operand);
            Append(")");
        }
        else
        {
            Visit(operand);
        }
    }

    private static bool IsLogical(SqlBinaryOperator op) => op is SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse;

    private static bool IsAssociative(SqlBinaryOperator op)
        => op is SqlBinaryOperator.Add or SqlBinaryOperator.Multiply or SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse
            or SqlBinaryOperator.BitwiseAnd or SqlBinaryOperator.BitwiseOr;

    /// <summary>Operator precedence; higher binds tighter. Leaves and functions are 100.</summary>
    protected virtual int GetPrecedence(SqlExpression expression)
        => expression switch
        {
            SqlBinaryExpression b => b.OperatorType switch
            {
                SqlBinaryOperator.OrElse => 10,
                SqlBinaryOperator.AndAlso => 20,
                SqlBinaryOperator.Equal or SqlBinaryOperator.NotEqual or SqlBinaryOperator.LessThan or SqlBinaryOperator.LessThanOrEqual
                    or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual => 40,
                SqlBinaryOperator.BitwiseOr or SqlBinaryOperator.ExclusiveOr or SqlBinaryOperator.BitwiseAnd => 50,
                SqlBinaryOperator.Add or SqlBinaryOperator.Subtract => 60,
                _ => 70,
            },
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not } => 30,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull } => 40,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Negate or SqlUnaryOperator.BitwiseNot } => 80,
            LikeExpression or InExpression => 40,
            _ => 100,
        };

    protected virtual string GetOperator(SqlBinaryExpression node)
        => node.OperatorType switch
        {
            SqlBinaryOperator.Add => node.Type == typeof(string) ? GetStringConcatOperator() : "+",
            SqlBinaryOperator.Subtract => "-",
            SqlBinaryOperator.Multiply => "*",
            SqlBinaryOperator.Divide => "/",
            SqlBinaryOperator.Modulo => "%",
            SqlBinaryOperator.BitwiseAnd => "&",
            SqlBinaryOperator.BitwiseOr => "|",
            SqlBinaryOperator.ExclusiveOr => "^",
            SqlBinaryOperator.AndAlso => "AND",
            SqlBinaryOperator.OrElse => "OR",
            SqlBinaryOperator.Equal => "=",
            SqlBinaryOperator.NotEqual => "<>",
            SqlBinaryOperator.LessThan => "<",
            SqlBinaryOperator.LessThanOrEqual => "<=",
            SqlBinaryOperator.GreaterThan => ">",
            SqlBinaryOperator.GreaterThanOrEqual => ">=",
            _ => throw new InvalidOperationException($"Unknown operator {node.OperatorType}."),
        };

    protected virtual string GetStringConcatOperator() => "||";

    protected internal override SqlExpression VisitUnary(SqlUnaryExpression node)
    {
        switch (node.OperatorType)
        {
            case SqlUnaryOperator.Not when node.Type == typeof(bool):
                Append("NOT (");
                Visit(node.Operand);
                Append(")");
                break;
            case SqlUnaryOperator.Not:
            case SqlUnaryOperator.BitwiseNot:
                Append("~");
                GenerateUnaryOperand(node);
                break;
            case SqlUnaryOperator.Negate:
                Append("-");
                GenerateUnaryOperand(node);
                break;
            case SqlUnaryOperator.IsNull:
                GenerateUnaryOperand(node);
                Append(" IS NULL");
                break;
            case SqlUnaryOperator.IsNotNull:
                GenerateUnaryOperand(node);
                Append(" IS NOT NULL");
                break;
            case SqlUnaryOperator.Convert:
                GenerateConvert(node);
                break;
        }

        return node;
    }

    private void GenerateUnaryOperand(SqlUnaryExpression node)
    {
        if (GetPrecedence(node.Operand) < GetPrecedence(node) || node.Operand is SqlUnaryExpression)
        {
            Append("(");
            Visit(node.Operand);
            Append(")");
        }
        else
        {
            Visit(node.Operand);
        }
    }

    protected virtual void GenerateConvert(SqlUnaryExpression node)
    {
        Append("CAST(");
        Visit(node.Operand);
        Append(" AS ");
        Append(node.TypeMapping?.StoreType ?? throw new InvalidOperationException("EF Micro: a CAST has no target type mapping."));
        Append(")");
    }

    protected internal override SqlExpression VisitFunction(SqlFunctionExpression node)
    {
        if (node.Schema is not null)
        {
            Append(DelimitIdentifier(node.Schema));
            Append(".");
        }

        Append(node.IsBuiltIn ? node.Name : DelimitIdentifier(node.Name));
        if (node.Arguments is not null)
        {
            Append("(");
            AppendList(node.Arguments, a => Visit(a));
            Append(")");
        }

        return node;
    }

    protected internal override SqlExpression VisitCase(CaseExpression node)
    {
        Append("CASE");
        if (node.Operand is not null)
        {
            Append(" ");
            Visit(node.Operand);
        }

        Indent();
        foreach (var clause in node.WhenClauses)
        {
            AppendLine();
            Append("WHEN ");
            Visit(clause.Test);
            Append(" THEN ");
            Visit(clause.Result);
        }

        if (node.ElseResult is not null)
        {
            AppendLine();
            Append("ELSE ");
            Visit(node.ElseResult);
        }

        Unindent();
        AppendLine();
        Append("END");
        return node;
    }

    protected internal override SqlExpression VisitIn(InExpression node)
    {
        Visit(node.Item);
        if (node.ValuesParameter is not null)
        {
            GenerateInParameter(node);
            return node;
        }

        Append(" IN (");
        if (node.Values is not null)
        {
            AppendList(node.Values, v => Visit(v));
        }
        else
        {
            Indent();
            AppendLine();
            Visit(node.Subquery);
            Unindent();
            AppendLine();
        }

        Append(")");
        return node;
    }

    /// <summary>Renders <c>IN</c> over a collection parameter (QRY-9). Providers implement it.</summary>
    protected virtual void GenerateInParameter(InExpression node)
        => throw new NotImplementedException("EF Micro: Contains over a local collection not implemented yet (QRY-9).");

    protected internal override SqlExpression VisitExists(ExistsExpression node)
    {
        Append("EXISTS (");
        Indent();
        AppendLine();
        Visit(node.Subquery);
        Unindent();
        AppendLine();
        Append(")");
        return node;
    }

    protected internal override SqlExpression VisitLike(LikeExpression node)
    {
        Visit(node.Match);
        Append(" LIKE ");
        Visit(node.Pattern);
        if (node.EscapeChar is not null)
        {
            Append(" ESCAPE ");
            Visit(node.EscapeChar);
        }

        return node;
    }

    protected internal override SqlExpression VisitScalarSubquery(ScalarSubqueryExpression node)
    {
        Append("(");
        Indent();
        AppendLine();
        Visit(node.Subquery);
        Unindent();
        AppendLine();
        Append(")");
        return node;
    }

    // ------------------------------------------------------------------ commands

    protected internal override SqlExpression VisitUpdateFromQuery(UpdateFromQueryCommand node)
        => throw new NotImplementedException("EF Micro: ExecuteUpdateAsync not implemented yet (WRT-5).");

    protected internal override SqlExpression VisitDeleteFromQuery(DeleteFromQueryCommand node)
        => throw new NotImplementedException("EF Micro: ExecuteDeleteAsync not implemented yet (WRT-5).");

    protected internal override SqlExpression VisitInsert(InsertCommand node)
        => throw new InvalidOperationException("EF Micro: INSERT commands are rendered by UpdateSqlGenerator.");

    protected internal override SqlExpression VisitUpdate(UpdateCommand node)
        => throw new InvalidOperationException("EF Micro: UPDATE commands are rendered by UpdateSqlGenerator.");

    protected internal override SqlExpression VisitDelete(DeleteCommand node)
        => throw new InvalidOperationException("EF Micro: DELETE commands are rendered by UpdateSqlGenerator.");
}

/// <summary>Prints a SQL tree for debugging with the base (ANSI) generator.</summary>
[Experimental("EFMICRO001")]
internal static class SqlTreePrinter
{
    public static string Print(SqlExpression node)
    {
        try
        {
            return new QuerySqlGenerator().Generate(node).CommandText;
        }
        catch (Exception e) when (e is InvalidOperationException or NotImplementedException)
        {
            return node.GetType().Name;
        }
    }
}
