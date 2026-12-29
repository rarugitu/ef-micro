using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>SQL text and the parameters it references, in order of first use.</summary>
[Experimental("EFMICRO001")]
public sealed class GeneratedSql(string commandText, IReadOnlyList<SqlParameterExpression> parameters)
{
    public string CommandText { get; } = commandText;

    public IReadOnlyList<SqlParameterExpression> Parameters { get; } = parameters;

    /// <summary>
    /// For parameters rendered from a collection parameter (QRY-9): where each one's value comes from. Parameters not in
    /// this map take the value extracted under their own name.
    /// </summary>
    public IReadOnlyDictionary<string, CollectionParameterSource>? CollectionParameters { get; init; }

    private Tuple<string, string[]>? _prefixedNames;

    public override string ToString() => CommandText;

    /// <summary>The parameter names with the provider's prefix, built once per statement text.</summary>
    internal string[] PrefixedNames(string prefix)
    {
        if (_prefixedNames is { } cached && string.Equals(cached.Item1, prefix, StringComparison.Ordinal))
        {
            return cached.Item2;
        }

        var names = new string[Parameters.Count];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = prefix + Parameters[i].Name;
        }

        _prefixedNames = Tuple.Create(prefix, names);
        return names;
    }
}

/// <summary>How a collection parameter (a local collection in <c>Contains</c>, QRY-9) is sent.</summary>
[Experimental("EFMICRO001")]
public enum CollectionParameterKind
{
    /// <summary>One scalar parameter per element (SQL Server <c>IN (@p_0, @p_1, …)</c>, padded).</summary>
    Element,

    /// <summary>The whole collection as a JSON array string (SQL Server <c>OPENJSON</c>, for very large lists).</summary>
    Json,

    /// <summary>The whole collection as a provider array (PostgreSQL <c>= ANY(@p)</c>).</summary>
    Array,
}

/// <summary>The source of a parameter rendered from a collection parameter.</summary>
[Experimental("EFMICRO001")]
public sealed record CollectionParameterSource(string CollectionName, CollectionParameterKind Kind, int Index, Storage.TypeMapping ElementMapping, bool SkipNulls)
{
    /// <summary>
    /// The index of the value bound to the element at <see cref="Index"/> in a list of <paramref name="count"/> non-null
    /// values: positions past the end (padding, QRY-9) repeat the last value.
    /// </summary>
    public int ValueIndex(int count) => Math.Min(Index, count - 1);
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
    private Dictionary<string, CollectionParameterSource>? _collectionParameters;
    private int _indent;
    private int _selectDepth;

    /// <summary>The prefix of parameter names in SQL text.</summary>
    public virtual string ParameterPrefix => "@";

    protected StringBuilder Sql => _sql;

    /// <summary>The parameter values of the execution being rendered, when the SQL depends on them (collection parameters).</summary>
    protected IReadOnlyDictionary<string, object?>? ParameterValues { get; private set; }

    /// <summary>
    /// Whether <see cref="GenerateInParameter"/> needs the parameter values, so the SQL text depends on each execution's
    /// collections (it is cached by <see cref="GetCollectionShapeKey"/>). The default expands collections to one
    /// parameter per element.
    /// </summary>
    public virtual bool RequiresCollectionValues => true;

    /// <summary>The maximum number of parameters a statement may use before collections switch to another strategy.</summary>
    protected virtual int MaxParameterCount => int.MaxValue;

    /// <summary>Renders <paramref name="node"/>.</summary>
    public virtual GeneratedSql Generate(SqlExpression node) => Generate(node, null);

    /// <summary>Renders <paramref name="node"/> for an execution with the given parameter values (QRY-9).</summary>
    public virtual GeneratedSql Generate(SqlExpression node, IReadOnlyDictionary<string, object?>? parameterValues)
    {
        _sql.Clear();
        _parameters.Clear();
        _parameterNames.Clear();
        _collectionParameters = null;
        _indent = 0;

        // A write command's source tables render like the FROM clause of a top-level SELECT, so derived tables joined
        // into ExecuteUpdate/ExecuteDelete are parenthesised and aliased like nested ones (W-5).
        _selectDepth = node is SqlCommandExpression ? 1 : 0;
        ParameterValues = parameterValues;
        try
        {
            Visit(node);
        }
        finally
        {
            ParameterValues = null;
        }

        return new GeneratedSql(_sql.ToString(), _parameters.ToArray()) { CollectionParameters = _collectionParameters };
    }

    /// <summary>
    /// A key identifying the SQL text rendered for these collection values (the padded size and whether there are nulls),
    /// so the text can be cached; <see langword="null"/> when the text does not depend on the values.
    /// </summary>
    public virtual string? GetCollectionShapeKey(IReadOnlyList<SqlParameterExpression> collectionParameters, IReadOnlyDictionary<string, object?> parameterValues, int otherParameterCount)
    {
        if (!RequiresCollectionValues)
        {
            return null;
        }

        var key = new StringBuilder();
        var used = otherParameterCount;
        foreach (var parameter in collectionParameters)
        {
            var (count, hasNull) = CountValues(parameterValues.GetValueOrDefault(parameter.Name));
            var padded = PaddedCount(count);
            var json = used + padded > MaxParameterCount;
            used += json ? 1 : padded;
            key.Append(json ? "J" : padded.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(hasNull ? "n" : string.Empty).Append(';');
        }

        return key.ToString();
    }

    /// <summary>Creates the ADO.NET parameter for a whole-collection parameter (<see cref="CollectionParameterKind.Array"/>).</summary>
    public virtual System.Data.Common.DbParameter CreateCollectionParameter(System.Data.Common.DbCommand command, string name, CollectionParameterSource source, object? value)
        => throw new NotSupportedException($"EF Micro: the provider does not support collection parameters of kind '{source.Kind}'.");

    /// <summary>Counts the non-null values of a collection parameter value and whether it contains null.</summary>
    protected static (int Count, bool HasNull) CountValues(object? value)
    {
        if (value is not System.Collections.IEnumerable enumerable)
        {
            return (0, false);
        }

        var count = 0;
        var hasNull = false;
        foreach (var item in enumerable)
        {
            if (item is null)
            {
                hasNull = true;
            }
            else
            {
                count++;
            }
        }

        return (count, hasNull);
    }

    /// <summary>Collection sizes are padded to the next power of two so few distinct SQL texts exist (QRY-9, QRY-10).</summary>
    protected static int PaddedCount(int count)
    {
        if (count <= 1)
        {
            return count;
        }

        var padded = 1;
        while (padded < count)
        {
            padded <<= 1;
        }

        return padded;
    }

    /// <summary>Records that <paramref name="parameter"/> takes its value from a collection parameter.</summary>
    protected void AddCollectionParameter(SqlParameterExpression parameter, CollectionParameterSource source)
    {
        (_collectionParameters ??= new Dictionary<string, CollectionParameterSource>(StringComparer.Ordinal))[parameter.Name] = source;
        if (_parameterNames.Add(parameter.Name))
        {
            _parameters.Add(parameter);
        }
    }

    /// <summary>The number of parameters referenced so far.</summary>
    protected int ParameterCount => OtherParameterCount + _parameters.Count;

    /// <summary>The number of parameters the command has besides those of the rendered expression, when that is only a part of it.</summary>
    internal int OtherParameterCount { get; set; }

    /// <summary>Quotes an identifier. The default uses ANSI double quotes.</summary>
    public virtual string DelimitIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Quotes a possibly schema-qualified name.</summary>
    public virtual string DelimitIdentifier(string name, string? schema)
        => schema is null ? DelimitIdentifier(name) : DelimitIdentifier(schema) + "." + DelimitIdentifier(name);

    /// <summary>Renders a parameter declaration for <c>ToQueryString</c> (QRY-11). The default is a SQL comment.</summary>
    public virtual string GenerateParameterDeclaration(SqlParameterExpression parameter, object? value)
        => $"-- {ParameterPrefix}{parameter.Name}='{EscapeForLineComment(FormatParameterValue(parameter, value))}'";

    /// <summary>
    /// Splits text into lines that are safe inside <c>-- </c> comments (QRY-12, PRD §9). Databases end line comments at
    /// different characters (PostgreSQL also at a bare carriage return), so every line terminator (CR, LF, NEL, LS, PS)
    /// splits, other control characters become spaces, and block comment markers are broken up.
    /// </summary>
    public static IEnumerable<string> SplitCommentLines(string text)
    {
        var line = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                yield return DefuseBlockComments(line.ToString());
                line.Clear();
                continue;
            }

            line.Append(char.IsControl(c) ? ' ' : c);
        }

        yield return DefuseBlockComments(line.ToString());
    }

    /// <summary>
    /// Makes a value safe inside a <c>-- </c> comment on one line: line terminators and other control characters are
    /// written as escapes (<c>\n</c>, <c>\r</c>, <c>\u0085</c>, …), and block comment markers are broken up.
    /// </summary>
    public static string EscapeForLineComment(string value)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var unsafeChar = char.IsControl(c) || c is '\u2028' or '\u2029';
            if (!unsafeChar)
            {
                builder?.Append(c);
                continue;
            }

            builder ??= new StringBuilder(value, 0, i, value.Length + 8);
            builder.Append(c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => "\\u" + ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        return DefuseBlockComments(builder?.ToString() ?? value);
    }

    private static string DefuseBlockComments(string text)
        => text.Contains("/*", StringComparison.Ordinal) || text.Contains("*/", StringComparison.Ordinal)
            ? text.Replace("/*", "/ *", StringComparison.Ordinal).Replace("*/", "* /", StringComparison.Ordinal)
            : text;

    protected static string FormatParameterValue(SqlParameterExpression parameter, object? value)
    {
        var providerValue = parameter.TypeMapping?.ToProviderValue(value) ?? value;
        return providerValue switch
        {
            null => "NULL",
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            DateTime dateTime => dateTime.ToString(dateTime.Kind == DateTimeKind.Utc ? "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", System.Globalization.CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture),
            bool b => b ? "True" : "False",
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
            foreach (var line in SplitCommentLines(tag))
            {
                Append("-- ");
                Append(line);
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
            case JoinType.Right:
                Append("RIGHT JOIN ");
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
            throw new InvalidOperationException($"EF Micro: a constant of type '{node.Type.Name}' has no type mapping. This is a bug in the query translator.");
        }

        if (node.Value is double.NaN or double.PositiveInfinity or double.NegativeInfinity or float.NaN or float.PositiveInfinity or float.NegativeInfinity)
        {
            Append(GenerateNonFiniteLiteral(Convert.ToDouble(node.Value, System.Globalization.CultureInfo.InvariantCulture), node.TypeMapping));
            return node;
        }

        Append(node.TypeMapping.GenerateSqlLiteral(node.Value));
        return node;
    }

    /// <summary>
    /// A NaN or infinite floating-point literal, which has no numeric literal syntax: <c>CAST('NaN' AS double precision)</c>
    /// (PostgreSQL's spelling). Providers whose floating-point types cannot hold these values throw.
    /// </summary>
    protected virtual string GenerateNonFiniteLiteral(double value, Storage.TypeMapping mapping)
        => $"CAST('{(double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity")}' AS {mapping.StoreType})";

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

    /// <summary>
    /// Renders an operand of a binary operator, parenthesized unless the dialect's precedence (<see cref="GetPrecedence"/>)
    /// gives the same tree without them (Q-4): a tighter-binding operand, a left operand at the same level (operators are
    /// left-associative), or a right operand that is the same associative operator (<c>a + (b + c)</c>). Comparisons never
    /// chain, and arithmetic and bitwise operators sharing a level (T-SQL) are parenthesized for clarity.
    /// </summary>
    private void GenerateOperand(SqlExpression operand, int parentPrecedence, bool isRight, SqlBinaryExpression parent)
    {
        var precedence = GetPrecedence(operand);
        bool needsParentheses;
        if (precedence != parentPrecedence)
        {
            needsParentheses = precedence < parentPrecedence;
        }
        else if (IsComparison(parent.OperatorType))
        {
            // Comparisons do not chain (PostgreSQL rejects "a > 1 = b"), so a predicate compared with something is parenthesized.
            needsParentheses = true;
        }
        else if (operand is SqlBinaryExpression child)
        {
            needsParentheses = isRight
                ? !CanFlattenRight(parent, child, parentPrecedence)
                : IsBitwise(child.OperatorType) != IsBitwise(parent.OperatorType);
        }
        else
        {
            needsParentheses = isRight;
        }

        needsParentheses |= operand is SqlBinaryExpression logical && IsLogical(logical.OperatorType) && IsLogical(parent.OperatorType)
                            && logical.OperatorType != parent.OperatorType;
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

    /// <summary>
    /// Whether <c>a op (b op c)</c> can be written <c>a op b op c</c>: the operator is associative, and the child's leftmost
    /// operand at the same level is the same operator (<c>a * (x % y * c)</c> must keep its parentheses).
    /// </summary>
    private bool CanFlattenRight(SqlBinaryExpression parent, SqlBinaryExpression child, int precedence)
    {
        while (true)
        {
            if (child.OperatorType != parent.OperatorType || !IsAssociative(parent))
            {
                return false;
            }

            if (child.Left is not SqlBinaryExpression left || GetPrecedence(left) != precedence)
            {
                return true;
            }

            child = left;
        }
    }

    private static bool IsLogical(SqlBinaryOperator op) => op is SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse;

    private static bool IsBitwise(SqlBinaryOperator op) => op is SqlBinaryOperator.BitwiseAnd or SqlBinaryOperator.BitwiseOr or SqlBinaryOperator.ExclusiveOr;

    private static bool IsComparison(SqlBinaryOperator op)
        => op is SqlBinaryOperator.Equal or SqlBinaryOperator.NotEqual or SqlBinaryOperator.LessThan or SqlBinaryOperator.LessThanOrEqual
            or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual;

    /// <summary>
    /// Whether <c>a op (b op c)</c> equals <c>a op b op c</c>: logical and bitwise operators, string concatenation, and
    /// integer addition and multiplication (floating-point and decimal arithmetic is not associative).
    /// </summary>
    private static bool IsAssociative(SqlBinaryExpression node)
        => node.OperatorType switch
        {
            SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse or SqlBinaryOperator.BitwiseAnd or SqlBinaryOperator.BitwiseOr
                or SqlBinaryOperator.ExclusiveOr => true,
            SqlBinaryOperator.Add => node.Type == typeof(string) || IsInteger(node.Type),
            SqlBinaryOperator.Multiply => IsInteger(node.Type),
            _ => false,
        };

    private static bool IsInteger(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(sbyte)
               || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong);
    }

    /// <summary>
    /// Operator precedence; higher binds tighter. Leaves and functions are 100. The default is PostgreSQL's: unary minus,
    /// then <c>* / %</c>, then <c>+ -</c>, then every other operator (<c>&amp;</c>, <c>|</c>, <c>#</c>, <c>||</c> and prefix
    /// <c>~</c>) at one level, then comparisons.
    /// </summary>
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
                SqlBinaryOperator.Add when b.Type == typeof(string) => 50,
                SqlBinaryOperator.Add or SqlBinaryOperator.Subtract => 60,
                _ => 70,
            },
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not } => 30,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull } => 40,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.BitwiseNot } => 50,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Negate } => 80,
            LikeExpression => 40,
            InExpression { ValuesParameter: not null } => 5,
            InExpression => 40,
            SqlTemplateExpression template => IsAtomicTemplate(template.Template) ? 100 : 5,
            _ => 100,
        };

    /// <summary>
    /// Whether a template renders as one operand that never needs parentheses: a function call (optionally followed by a
    /// PostgreSQL <c>::type</c> cast), or text wrapped in one pair of parentheses.
    /// </summary>
    private static bool IsAtomicTemplate(string template)
    {
        var text = template.AsSpan().Trim();
        var start = 0;
        while (start < text.Length && (char.IsAsciiLetterOrDigit(text[start]) || text[start] == '_'))
        {
            start++;
        }

        if (start >= text.Length || text[start] != '(' || (start > 0 && char.IsAsciiDigit(text[0])))
        {
            return false;
        }

        // Find the parenthesis closing the one at 'start'; quoted text is skipped.
        var depth = 0;
        var quoted = false;
        var end = -1;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '(')
            {
                depth++;
            }
            else if (!quoted && c == ')' && --depth == 0)
            {
                end = i;
                break;
            }
        }

        if (end < 0)
        {
            return false;
        }

        var rest = text[(end + 1)..];
        if (rest.IsEmpty)
        {
            return true;
        }

        if (!rest.StartsWith("::", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in rest[2..])
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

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
            case SqlUnaryOperator.Not when node.Type == typeof(bool) || node.Type == typeof(bool?):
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
        // IS [NOT] NULL of a predicate needs parentheses too ("a > 1 IS NULL" is "a > (1 IS NULL)" on PostgreSQL). The
        // operand of a prefix operator is parenthesized unless it is atomic: prefix operators bind differently per dialect
        // (PostgreSQL reads "~a + b" as "~(a + b)"), and "-" before a negative literal would start a "--" comment.
        var precedence = GetPrecedence(node.Operand);
        var prefix = node.OperatorType is SqlUnaryOperator.Negate or SqlUnaryOperator.BitwiseNot or SqlUnaryOperator.Not;
        if (precedence < GetPrecedence(node)
            || (precedence == GetPrecedence(node) && node.OperatorType is SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull)
            || (prefix && (precedence < 100 || IsNegativeLiteral(node.Operand)))
            || node.Operand is SqlUnaryExpression { OperatorType: not SqlUnaryOperator.Convert })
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

    /// <summary>Whether <paramref name="expression"/> is a numeric literal rendered with a leading minus sign.</summary>
    protected static bool IsNegativeLiteral(SqlExpression expression)
        => expression is SqlConstantExpression constant && constant.Value switch
        {
            sbyte v => v < 0,
            short v => v < 0,
            int v => v < 0,
            long v => v < 0,
            decimal v => v < 0,
            float v => float.IsNegative(v),
            double v => double.IsNegative(v),
            _ => false,
        };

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
        if (node.ValuesParameter is not null)
        {
            GenerateInParameter(node);
            return node;
        }

        if (node.Values is { Count: 0 })
        {
            Append(node.IsNegated ? "1 = 1" : "0 = 1");
            return node;
        }

        VisitInItem(node.Item);
        Append(node.IsNegated ? " NOT IN (" : " IN (");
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

    /// <summary>
    /// Renders <c>IN</c> over a collection parameter (QRY-9) for the current execution's values: one parameter per
    /// non-null element, padded to a power of two by repeating the last element, with C# null semantics (QRY-7).
    /// Providers can switch strategy for large lists (<see cref="GenerateLargeCollectionIn"/>) or render the
    /// collection as a single parameter.
    /// </summary>
    protected virtual void GenerateInParameter(InExpression node)
    {
        var parameter = node.ValuesParameter!;
        if (ParameterValues is null)
        {
            throw new InvalidOperationException(
                $"EF Micro: the SQL for the collection parameter '{parameter.Name}' depends on its values; render it with the parameter values.");
        }

        var value = ParameterValues.GetValueOrDefault(parameter.Name);
        var (count, hasNull) = CountValues(value);
        var mapping = parameter.TypeMapping ?? throw new InvalidOperationException($"EF Micro: the collection parameter '{parameter.Name}' has no type mapping.");
        var itemNullable = SqlNullability.IsNullable(node.Item);
        var matchNull = hasNull && itemNullable;

        if (count == 0)
        {
            if (matchNull)
            {
                VisitInItem(node.Item);
                Append(node.IsNegated ? " IS NOT NULL" : " IS NULL");
            }
            else
            {
                Append(node.IsNegated ? "1 = 1" : "0 = 1");
            }

            return;
        }

        // C#: list.Contains(x) is true for a null x when the list holds null; NOT IN must also be true for a null x otherwise.
        var extra = node.IsNegated ? itemNullable : matchNull;
        if (extra)
        {
            Append("(");
        }

        VisitInItem(node.Item);
        Append(node.IsNegated ? " NOT IN " : " IN ");
        var padded = PaddedCount(count);
        if (ParameterCount + padded > MaxParameterCount)
        {
            GenerateLargeCollectionIn(parameter, mapping);
        }
        else
        {
            Append("(");
            for (var i = 0; i < padded; i++)
            {
                if (i > 0)
                {
                    Append(", ");
                }

                var element = new SqlParameterExpression(parameter.Name + "_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), mapping.ClrType, mapping, isNullable: false);
                // The position, not the value index: the text is reused for every count with the same padded size, so the
                // padding (repeating the last value) is resolved when the values are bound (CollectionParameterSource.ValueIndex).
                AddCollectionParameter(element, new CollectionParameterSource(parameter.Name, CollectionParameterKind.Element, i, mapping, SkipNulls: true));
                Append(ParameterPrefix);
                Append(element.Name);
            }

            Append(")");
        }

        if (extra)
        {
            var notNull = node.IsNegated && hasNull;
            Append(notNull ? " AND " : " OR ");
            VisitInItem(node.Item);
            Append(notNull ? " IS NOT NULL)" : " IS NULL)");
        }
    }

    /// <summary>
    /// Renders the item of <c>IN</c>, <c>= ANY</c> or a null test: a condition is parenthesized, because these bind tighter
    /// than <c>AND</c>, <c>OR</c>, <c>NOT</c> and at least as tight as a comparison (<c>a OR b IN (…)</c> is <c>a OR (b IN (…))</c>).
    /// </summary>
    protected void VisitInItem(SqlExpression item)
    {
        var isCondition = item is SqlBinaryExpression { IsCondition: true } or LikeExpression or InExpression
            or SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not or SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull };
        if (isCondition)
        {
            Append("(");
        }

        Visit(item);
        if (isCondition)
        {
            Append(")");
        }
    }

    /// <summary>Renders the parenthesized value list of an <c>IN</c> whose collection is too large for one parameter per element.</summary>
    protected virtual void GenerateLargeCollectionIn(SqlParameterExpression parameter, Storage.TypeMapping elementMapping)
        => throw new InvalidOperationException(
            $"EF Micro: the collection parameter '{parameter.Name}' has more elements than the provider allows parameters in one command.");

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

    protected internal override SqlExpression VisitTemplate(SqlTemplateExpression node)
    {
        var template = node.Template;
        var start = 0;
        while (start < template.Length)
        {
            var open = template.IndexOf('{', start);
            if (open < 0)
            {
                Append(template[start..]);
                break;
            }

            var close = template.IndexOf('}', open);
            Append(template[start..open]);
            var index = int.Parse(template.AsSpan(open + 1, close - open - 1), System.Globalization.CultureInfo.InvariantCulture);
            var argument = node.Arguments[index];
            if (argument is SqlBinaryExpression or SqlTemplateExpression or LikeExpression or InExpression
                || argument is SqlUnaryExpression { OperatorType: not SqlUnaryOperator.Convert })
            {
                Append("(");
                Visit(argument);
                Append(")");
            }
            else
            {
                Visit(argument);
            }

            start = close + 1;
        }

        return node;
    }

    // ------------------------------------------------------------------ commands

    /// <summary>
    /// Renders ExecuteUpdate (WRT-5). The source select's first table is the target (same alias); the remaining tables
    /// are inner joins. The default is the PostgreSQL/ANSI form: <c>UPDATE t AS a SET c = v FROM … WHERE …</c>. The
    /// source's tags (<c>TagWith</c>, QRY-12) are rendered as comments before the statement.
    /// </summary>
    protected internal override SqlExpression VisitUpdateFromQuery(UpdateFromQueryCommand node)
    {
        GenerateTags(node.Source);
        Append("UPDATE ");
        Visit(node.Target);
        AppendLine();
        Append("SET ");
        AppendList(node.Setters, s =>
        {
            Append(DelimitIdentifier(s.Column.Name));
            Append(" = ");
            Visit(s.Value);
        });
        GenerateWriteSource(node.Source, "FROM ");
        Append(";");
        return node;
    }

    /// <summary>Renders ExecuteDelete (WRT-5): <c>DELETE FROM t AS a USING … WHERE …</c>.</summary>
    protected internal override SqlExpression VisitDeleteFromQuery(DeleteFromQueryCommand node)
    {
        GenerateTags(node.Source);
        Append("DELETE FROM ");
        Visit(node.Target);
        GenerateWriteSource(node.Source, "USING ");
        Append(";");
        return node;
    }

    /// <summary>
    /// Whether ExecuteUpdate/ExecuteDelete commands end with a <c>SELECT</c> of their own affected-row count, which is
    /// read instead of the ADO.NET rows-affected value (on SQL Server that value includes rows changed by triggers and is
    /// -1 under <c>SET NOCOUNT ON</c>).
    /// </summary>
    public virtual bool WriteCommandsSelectRowCount => false;

    /// <summary>Renders the other tables of a write command as a comma list with their join conditions moved to WHERE.</summary>
    protected void GenerateWriteSource(SelectExpression source, string keyword)
    {
        SqlExpression? predicate = null;
        if (source.Tables.Count > 1)
        {
            AppendLine();
            Append(keyword);
            for (var i = 1; i < source.Tables.Count; i++)
            {
                if (i > 1)
                {
                    Append(", ");
                }

                var join = (JoinExpression)source.Tables[i];
                Visit(join.Table);
                if (join.JoinPredicate is { } joinPredicate)
                {
                    predicate = predicate is null ? joinPredicate : new SqlBinaryExpression(SqlBinaryOperator.AndAlso, predicate, joinPredicate, typeof(bool), joinPredicate.TypeMapping);
                }
            }
        }

        if (source.Predicate is { } where)
        {
            predicate = predicate is null ? where : new SqlBinaryExpression(SqlBinaryOperator.AndAlso, predicate, where, typeof(bool), where.TypeMapping);
        }

        if (predicate is not null)
        {
            AppendLine();
            Append("WHERE ");
            Visit(predicate);
        }
    }

    /// <summary>Renders the tables of a write command's source after the target: joins on new lines.</summary>
    protected void GenerateJoins(SelectExpression source, int skip)
    {
        for (var i = skip; i < source.Tables.Count; i++)
        {
            AppendLine();
            Visit(source.Tables[i]);
        }
    }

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
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            return node.GetType().Name;
        }
    }
}
