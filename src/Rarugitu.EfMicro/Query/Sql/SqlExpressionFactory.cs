using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>
/// Creates SQL nodes and infers type mappings: a parameter or constant compared with a column takes the column's
/// mapping (including its value converter, VAL-5); anything left without a mapping gets the default for its CLR type.
/// </summary>
[Experimental("EFMICRO001")]
public class SqlExpressionFactory
{
    private readonly TypeMapping _boolMapping;

    public SqlExpressionFactory(TypeMappingSource typeMappingSource)
    {
        TypeMappingSource = typeMappingSource;
        _boolMapping = typeMappingSource.GetMapping(typeof(bool));
    }

    public TypeMappingSource TypeMappingSource { get; }

    public TypeMapping BoolTypeMapping => _boolMapping;

    // ------------------------------------------------------------ type mapping inference

    /// <summary>Applies the default mapping for the CLR type to nodes that have none.</summary>
    [return: NotNullIfNotNull(nameof(expression))]
    public SqlExpression? ApplyDefaultTypeMapping(SqlExpression? expression)
        => expression is null || expression.TypeMapping is not null
            ? expression
            : ApplyTypeMapping(expression, TypeMappingSource.FindMapping(expression.Type));

    /// <summary>Applies <paramref name="typeMapping"/> to a node without one (parameters, constants, and composites of them).</summary>
    [return: NotNullIfNotNull(nameof(expression))]
    public virtual SqlExpression? ApplyTypeMapping(SqlExpression? expression, TypeMapping? typeMapping)
    {
        if (expression is null || expression.TypeMapping is not null || typeMapping is null)
        {
            return expression;
        }

        return expression switch
        {
            SqlConstantExpression constant => constant.WithTypeMapping(typeMapping),
            SqlParameterExpression parameter => parameter.WithTypeMapping(typeMapping),
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Negate } unary
                => new SqlUnaryExpression(unary.OperatorType, ApplyTypeMapping(unary.Operand, typeMapping), unary.Type, typeMapping),
            SqlBinaryExpression { IsCondition: false } binary => new SqlBinaryExpression(
                binary.OperatorType,
                ApplyTypeMapping(binary.Left, typeMapping),
                ApplyTypeMapping(binary.Right, typeMapping),
                binary.Type,
                typeMapping),
            CaseExpression @case => new CaseExpression(
                @case.Operand,
                @case.WhenClauses.Select(c => new CaseWhenClause(c.Test, ApplyTypeMapping(c.Result, typeMapping))).ToList(),
                ApplyTypeMapping(@case.ElseResult, typeMapping),
                @case.Type,
                typeMapping),
            SqlFunctionExpression function => new SqlFunctionExpression(function.Name, function.Arguments, function.Type, typeMapping, function.Schema, function.IsBuiltIn, function.IsNullable),
            _ => expression,
        };
    }

    private (SqlExpression Left, SqlExpression Right) InferPair(SqlExpression left, SqlExpression right)
    {
        var mapping = left.TypeMapping ?? right.TypeMapping ?? TypeMappingSource.FindMapping(left.Type) ?? TypeMappingSource.FindMapping(right.Type);
        return (ApplyTypeMapping(left, mapping), ApplyTypeMapping(right, mapping));
    }

    // ------------------------------------------------------------ binary / unary

    public SqlBinaryExpression MakeBinary(SqlBinaryOperator operatorType, SqlExpression left, SqlExpression right, Type? resultType = null)
    {
        switch (operatorType)
        {
            case SqlBinaryOperator.Equal or SqlBinaryOperator.NotEqual or SqlBinaryOperator.LessThan or SqlBinaryOperator.LessThanOrEqual
                or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual:
            {
                var (l, r) = InferPair(left, right);
                return new SqlBinaryExpression(operatorType, l, r, typeof(bool), _boolMapping);
            }

            case SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse:
                return new SqlBinaryExpression(operatorType, ApplyTypeMapping(left, _boolMapping), ApplyTypeMapping(right, _boolMapping), typeof(bool), _boolMapping);

            default:
            {
                var (l, r) = InferPair(left, right);
                return new SqlBinaryExpression(operatorType, l, r, resultType ?? left.Type, l.TypeMapping);
            }
        }
    }

    /// <summary>
    /// <c>left / right</c>. Integers are divided as integers, but a <c>ulong</c> is stored as a decimal: providers must remove
    /// the fraction there (see <see cref="IsDecimalInteger"/>).
    /// </summary>
    protected internal virtual SqlExpression Divide(SqlExpression left, SqlExpression right, Type resultType)
        => MakeBinary(SqlBinaryOperator.Divide, left, right, resultType);

    /// <summary>Whether a value is a C# integer stored as a decimal (<c>ulong</c>).</summary>
    protected static bool IsDecimalInteger(SqlExpression value)
        => (Nullable.GetUnderlyingType(value.Type) ?? value.Type) == typeof(ulong) && value.TypeMapping?.ProviderClrType == typeof(decimal);

    public SqlBinaryExpression Equal(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.Equal, left, right);

    public SqlBinaryExpression NotEqual(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.NotEqual, left, right);

    public SqlBinaryExpression GreaterThan(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.GreaterThan, left, right);

    public SqlBinaryExpression GreaterThanOrEqual(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.GreaterThanOrEqual, left, right);

    public SqlBinaryExpression LessThan(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.LessThan, left, right);

    public SqlBinaryExpression LessThanOrEqual(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.LessThanOrEqual, left, right);

    public SqlBinaryExpression AndAlso(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.AndAlso, left, right);

    public SqlBinaryExpression OrElse(SqlExpression left, SqlExpression right) => MakeBinary(SqlBinaryOperator.OrElse, left, right);

    /// <summary>Combines two optional predicates with AND.</summary>
    public SqlExpression? AndAlsoOptional(SqlExpression? left, SqlExpression? right)
        => left is null ? right : right is null ? left : AndAlso(left, right);

    public SqlUnaryExpression Not(SqlExpression operand)
        => new(SqlUnaryOperator.Not, ApplyDefaultTypeMapping(operand), operand.Type, operand.Type == typeof(bool) ? _boolMapping : operand.TypeMapping);

    public SqlUnaryExpression Negate(SqlExpression operand)
    {
        var mapped = ApplyDefaultTypeMapping(operand);
        return new(SqlUnaryOperator.Negate, mapped, operand.Type, mapped.TypeMapping);
    }

    /// <summary><c>x IS NULL</c>; a CAST is null exactly when its operand is, so <c>CAST(x AS t) IS NULL</c> tests <c>x</c>.</summary>
    public SqlUnaryExpression IsNull(SqlExpression operand) => new(SqlUnaryOperator.IsNull, ApplyDefaultTypeMapping(StripConvert(operand)), typeof(bool), _boolMapping);

    public SqlUnaryExpression IsNotNull(SqlExpression operand) => new(SqlUnaryOperator.IsNotNull, ApplyDefaultTypeMapping(StripConvert(operand)), typeof(bool), _boolMapping);

    private static SqlExpression StripConvert(SqlExpression operand)
    {
        while (operand is SqlUnaryExpression { OperatorType: SqlUnaryOperator.Convert } convert)
        {
            operand = convert.Operand;
        }

        return operand;
    }

    public SqlUnaryExpression Convert(SqlExpression operand, Type type, TypeMapping? typeMapping = null)
        => new(SqlUnaryOperator.Convert, ApplyDefaultTypeMapping(operand), type, typeMapping ?? TypeMappingSource.GetMapping(type));

    // ------------------------------------------------------------ leaves

    public SqlConstantExpression Constant(object? value, Type? type = null, TypeMapping? typeMapping = null)
    {
        type ??= value?.GetType() ?? typeof(object);
        return new SqlConstantExpression(value, type, typeMapping ?? TypeMappingSource.FindMapping(type));
    }

    /// <summary>
    /// A constant the translation itself adds (not a value of the query, such as the 0.5 of a rounding rule or a unit
    /// name): always rendered as a literal, never sent as a parameter (S-5).
    /// </summary>
    protected internal SqlConstantExpression InlineConstant(object? value, Type? type = null, TypeMapping? typeMapping = null)
    {
        var constant = Constant(value, type, typeMapping);
        return new SqlConstantExpression(constant.Value, constant.Type, constant.TypeMapping) { IsInline = true };
    }

    public SqlParameterExpression Parameter(string name, Type type, TypeMapping? typeMapping = null, bool isNullable = true)
        => new(name, type, typeMapping, isNullable);

    public SqlFragmentExpression Fragment(string sql) => new(sql);

    // ------------------------------------------------------------ composites

    public SqlFunctionExpression Function(string name, IReadOnlyList<SqlExpression>? arguments, Type returnType, TypeMapping? typeMapping = null, bool isNullable = true)
        => new(name, arguments?.Select(a => a is SqlFragmentExpression ? a : ApplyDefaultTypeMapping(a)).ToList(), returnType, typeMapping ?? TypeMappingSource.FindMapping(returnType), null, true, isNullable);

    public CaseExpression Case(IReadOnlyList<CaseWhenClause> whenClauses, SqlExpression? elseResult)
    {
        // No result has a mapping (only constants and parameters): leave the CASE without one, so the other side of a
        // comparison or the target column of a setter supplies it (a value converter must not be lost to the CLR default).
        var mapping = whenClauses.Select(c => c.Result.TypeMapping).FirstOrDefault(m => m is not null) ?? elseResult?.TypeMapping;
        var type = whenClauses.Count > 0 ? whenClauses[0].Result.Type : elseResult?.Type ?? typeof(object);
        return new CaseExpression(
            null,
            whenClauses.Select(c => new CaseWhenClause(ApplyTypeMapping(c.Test, _boolMapping), ApplyTypeMapping(c.Result, mapping))).ToList(),
            ApplyTypeMapping(elseResult, mapping),
            type,
            mapping);
    }

    public LikeExpression Like(SqlExpression match, SqlExpression pattern, SqlExpression? escapeChar = null)
    {
        var mapping = TextArgumentMapping(match.TypeMapping ?? pattern.TypeMapping);
        var (m, p) = InferPair(ApplyTypeMapping(match, mapping), ApplyTypeMapping(pattern, mapping));
        return new LikeExpression(m, p, ApplyDefaultTypeMapping(ApplyTypeMapping(escapeChar, mapping)), _boolMapping);
    }

    /// <summary>
    /// The mapping of a value used with text of <paramref name="mapping"/> other than in a comparison: a LIKE pattern, the
    /// argument of a string function, or text joined to it. Providers whose fixed-length types pad values return the
    /// variable-length type. The default is <paramref name="mapping"/>.
    /// </summary>
    protected internal virtual TypeMapping? TextArgumentMapping(TypeMapping? mapping) => mapping;

    /// <summary>Joins two non-null texts: <c>a || b</c>.</summary>
    protected internal virtual SqlExpression Concat(SqlExpression left, SqlExpression right)
    {
        var mapping = TextArgumentMapping(left.TypeMapping ?? right.TypeMapping);
        return MakeBinary(SqlBinaryOperator.Add, ApplyTypeMapping(left, mapping), ApplyTypeMapping(right, mapping), typeof(string));
    }

    public ExistsExpression Exists(SelectExpression subquery) => new(subquery, _boolMapping);

    public InExpression In(SqlExpression item, IReadOnlyList<SqlExpression> values)
    {
        var mapping = item.TypeMapping ?? values.Select(v => v.TypeMapping).FirstOrDefault(m => m is not null) ?? TypeMappingSource.FindMapping(item.Type);
        return new InExpression(ApplyTypeMapping(item, mapping), values.Select(v => ApplyTypeMapping(v, mapping)).ToList(), null, null, _boolMapping);
    }

    public InExpression In(SqlExpression item, SqlParameterExpression valuesParameter)
        => new(ApplyDefaultTypeMapping(item), null, valuesParameter, null, _boolMapping);

    public InExpression In(SqlExpression item, SelectExpression subquery)
        => new(ApplyDefaultTypeMapping(item), null, null, subquery, _boolMapping);
    // ------------------------------------------------------------ aggregates (QRY-2)

    /// <summary><c>COUNT(*)</c>, <c>COUNT(x)</c> or <c>COUNT(DISTINCT x)</c>; providers render the long form and casts.</summary>
    public virtual SqlExpression Count(bool isLong, SqlExpression? argument = null, bool distinct = false)
    {
        SqlExpression operand = argument is null
            ? Fragment("*")
            : distinct ? new SqlTemplateExpression("DISTINCT {0}", [ApplyDefaultTypeMapping(argument)], argument.Type, argument.TypeMapping) : ApplyDefaultTypeMapping(argument);
        return Function("COUNT", [operand], isLong ? typeof(long) : typeof(int), isNullable: false);
    }

    /// <summary><c>COALESCE(SUM(x), 0)</c>: the sum of no rows is 0, as in LINQ.</summary>
    public virtual SqlExpression Sum(SqlExpression operand, Type resultType)
    {
        operand = ApplyDefaultTypeMapping(operand);
        var type = Nullable.GetUnderlyingType(resultType) ?? resultType;
        var sum = Function("SUM", [operand], resultType, operand.TypeMapping);
        var zero = InlineConstant(System.Convert.ChangeType(0, type, System.Globalization.CultureInfo.InvariantCulture), type, operand.TypeMapping);
        return Function("COALESCE", [sum, zero], resultType, operand.TypeMapping, isNullable: false);
    }

    /// <summary><c>AVG</c> over a floating-point value (integers are cast first, as SQL averages them as integers).</summary>
    public virtual SqlExpression Average(SqlExpression operand, Type resultType)
    {
        operand = ApplyDefaultTypeMapping(operand);
        var operandType = Nullable.GetUnderlyingType(operand.Type) ?? operand.Type;
        var resultUnderlying = Nullable.GetUnderlyingType(resultType) ?? resultType;
        if (operandType == typeof(decimal))
        {
            return Function("AVG", [operand], resultType, operand.TypeMapping);
        }

        var doubleMapping = TypeMappingSource.GetMapping(typeof(double));
        var argument = operandType == typeof(double)
            ? operand
            : operand is SqlTemplateExpression { Template: "DISTINCT {0}" } distinct // AVG(DISTINCT CAST(x AS …)), not AVG(CAST(DISTINCT x AS …))
                ? new SqlTemplateExpression(distinct.Template, [Convert(distinct.Arguments[0], typeof(double), doubleMapping)], typeof(double), doubleMapping)
                : Convert(operand, typeof(double), doubleMapping);
        SqlExpression average = Function("AVG", [argument], typeof(double), doubleMapping);
        if (resultUnderlying == typeof(float))
        {
            average = Convert(average, resultType, TypeMappingSource.GetMapping(typeof(float)));
        }

        return average;
    }

    /// <summary><c>MIN(x)</c> or <c>MAX(x)</c>; booleans use <c>bool_and</c>/<c>bool_or</c> (PostgreSQL has no MIN/MAX of boolean).</summary>
    public virtual SqlExpression MinMax(string function, SqlExpression operand, Type resultType)
    {
        operand = ApplyDefaultTypeMapping(operand);
        return IsStoredBoolean(operand)
            ? Function(function == "MIN" ? "bool_and" : "bool_or", [operand], resultType, operand.TypeMapping)
            : Function(function, [operand], resultType, operand.TypeMapping);
    }

    /// <summary>A <see cref="bool"/> value stored as the database's boolean type (not converted to a number or text).</summary>
    protected static bool IsStoredBoolean(SqlExpression operand)
        => (Nullable.GetUnderlyingType(operand.Type) ?? operand.Type) == typeof(bool)
           && (operand.TypeMapping is null || operand.TypeMapping.Converter is null || operand.TypeMapping.ProviderClrType == typeof(bool));

    // ------------------------------------------------------------ date and time (Q-11)

    /// <summary>
    /// <c>DateTime ± TimeSpan</c>, <c>DateTime - DateTime</c> or <c>TimeSpan ± TimeSpan</c> (and the DateTimeOffset forms),
    /// each operand in its own store type and the result in the store type of <paramref name="resultType"/>. Returns
    /// <see langword="null"/> when the database has no interval type. The default is PostgreSQL's interval arithmetic.
    /// </summary>
    public virtual SqlExpression? DateArithmetic(SqlBinaryOperator operatorType, SqlExpression left, SqlExpression right, Type resultType)
    {
        left = ApplyDefaultTypeMapping(left);
        right = ApplyDefaultTypeMapping(right);
        var resultUnderlying = Nullable.GetUnderlyingType(resultType) ?? resultType;
        var mapping = resultUnderlying == (Nullable.GetUnderlyingType(left.Type) ?? left.Type) ? left.TypeMapping : TypeMappingSource.FindMapping(resultUnderlying);
        return new SqlBinaryExpression(operatorType, left, right, resultType, mapping);
    }

    /// <summary>The seconds between two dates or date-times, as a double. The default is <c>date_part('epoch', later - earlier)</c>.</summary>
    public virtual SqlExpression DateDifferenceSeconds(SqlExpression later, SqlExpression earlier)
        => IntervalSeconds(DateArithmetic(SqlBinaryOperator.Subtract, later, earlier, typeof(TimeSpan))!);

    /// <summary>The length of a TimeSpan value in seconds, as a double. The default is <c>date_part('epoch', x)</c>.</summary>
    public virtual SqlExpression IntervalSeconds(SqlExpression interval)
        => Function("date_part", [InlineConstant("epoch", typeof(string)), ApplyDefaultTypeMapping(interval)], typeof(double), TypeMappingSource.GetMapping(typeof(double)));

    // ------------------------------------------------------------ string matching (QRY-4)

    /// <summary>Escapes LIKE wildcards in a pattern built from a value. The default escapes <c>%</c>, <c>_</c> and <c>\</c>.</summary>
    public virtual string EscapeLikePattern(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 4);
        foreach (var c in value)
        {
            if (IsLikeWildcard(c))
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>The characters that need escaping in a LIKE pattern.</summary>
    protected virtual bool IsLikeWildcard(char c) => c is '%' or '_' or '\\';

    /// <summary>The ESCAPE character for patterns escaped with <see cref="EscapeLikePattern"/>, or <see langword="null"/> when the database's default (backslash) applies.</summary>
    public virtual SqlExpression? LikeEscapeCharacter => null;

    /// <summary>Translates <c>instance.Contains(value)</c> when <paramref name="value"/> is a column or expression.</summary>
    public virtual SqlExpression StringContains(SqlExpression instance, SqlExpression value)
        => GreaterThan(Function("strpos", [instance, value], typeof(int)), Constant(0, typeof(int)));

    /// <summary>Translates <c>instance.StartsWith(value)</c> when <paramref name="value"/> is a column or expression.</summary>
    public virtual SqlExpression StringStartsWith(SqlExpression instance, SqlExpression value)
        => Equal(Function("left", [instance, Function("length", [value], typeof(int))], typeof(string), instance.TypeMapping), value);

    /// <summary>Translates <c>instance.EndsWith(value)</c> when <paramref name="value"/> is a column or expression.</summary>
    public virtual SqlExpression StringEndsWith(SqlExpression instance, SqlExpression value)
        => Equal(Function("right", [instance, Function("length", [value], typeof(int))], typeof(string), instance.TypeMapping), value);

    /// <summary>The UTF-16 code of a one-character string: <c>(int)c</c> for a <c>char</c> stored as text. The default is <c>ascii(x)</c>.</summary>
    public virtual SqlExpression CharCode(SqlExpression operand, Type type)
        => Function("ascii", [operand], type, TypeMappingSource.GetMapping(typeof(int)));

    /// <summary>The character with the given code: <c>(char)n</c>. The default is <c>chr(x)</c>.</summary>
    public virtual SqlExpression CharFromCode(SqlExpression code, Type type, TypeMapping charMapping)
        => Function("chr", [code], type, charMapping);

    /// <summary>Whether <c>CAST(x AS integer)</c> truncates a fraction as C# does (true on SQL Server; PostgreSQL rounds).</summary>
    public virtual bool CastTruncatesFractions => false;

    /// <summary>Removes the fraction: <c>trunc(x)</c>.</summary>
    public virtual SqlExpression Truncate(SqlExpression operand)
    {
        operand = ApplyDefaultTypeMapping(operand);
        return Function("trunc", [operand], operand.Type, operand.TypeMapping);
    }

    /// <summary>Rounds half away from zero to a whole number: <c>round(x)</c>.</summary>
    public virtual SqlExpression RoundToWhole(SqlExpression operand)
    {
        operand = ApplyDefaultTypeMapping(operand);
        return Function("round", [operand], operand.Type, operand.TypeMapping);
    }

    /// <summary>
    /// Rounds to a whole number with ties to even, as <c>Convert.ToInt32(decimal)</c> does:
    /// <c>CASE WHEN ABS(x - TRUNC(x)) = 0.5 THEN 2 * ROUND(x / 2) ELSE ROUND(x) END</c>.
    /// </summary>
    public SqlExpression RoundHalfToEven(SqlExpression operand)
    {
        operand = ApplyDefaultTypeMapping(operand);
        var type = Nullable.GetUnderlyingType(operand.Type) ?? operand.Type;
        SqlExpression Number(double value) => InlineConstant(System.Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture), type, operand.TypeMapping);
        var fraction = Function(
            "ABS",
            [MakeBinary(SqlBinaryOperator.Subtract, operand, Truncate(operand), operand.Type)],
            operand.Type,
            operand.TypeMapping);
        var tie = Equal(fraction, Number(0.5));
        var evenHalf = MakeBinary(SqlBinaryOperator.Multiply, Number(2), RoundToWhole(MakeBinary(SqlBinaryOperator.Divide, operand, Number(2), operand.Type)), operand.Type);
        return Case([new CaseWhenClause(tie, evenHalf)], RoundToWhole(operand));
    }

    /// <summary>Converts a value to text for string concatenation (<c>"#" + o.Id</c>).</summary>
    public virtual SqlExpression ToText(SqlExpression operand)
        => Convert(operand, typeof(string), TypeMappingSource.GetMapping(typeof(string)));
}
