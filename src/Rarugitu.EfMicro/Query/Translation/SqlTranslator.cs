using System.Linq.Expressions;
using System.Reflection;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Translates a lambda body (a C# expression over entity parameters) into a scalar SQL expression (ARCHITECTURE.md §6
/// step 4). Members map to columns (including complex type members), captured values are already
/// <see cref="QueryParameterExpression"/>s, and method calls go through the provider's and the core's translators.
/// C# null semantics (QRY-7) are applied to equality.
/// </summary>
internal sealed class SqlTranslator
{
    private readonly QueryCompilationContext _context;
    private readonly Dictionary<ParameterExpression, EntityProjection> _scope = [];

    public SqlTranslator(QueryCompilationContext context) => _context = context;

    private SqlExpressionFactory Sql => _context.SqlFactory;

    /// <summary>Translates <paramref name="lambda"/>'s body with its first parameter bound to <paramref name="source"/>.</summary>
    public SqlExpression TranslateLambda(LambdaExpression lambda, EntityProjection source)
    {
        _scope[lambda.Parameters[0]] = source;
        try
        {
            return Sql.ApplyDefaultTypeMapping(Translate(lambda.Body));
        }
        finally
        {
            _scope.Remove(lambda.Parameters[0]);
        }
    }

    /// <summary>Translates a predicate lambda; the result is a boolean SQL expression.</summary>
    public SqlExpression TranslatePredicate(LambdaExpression lambda, EntityProjection source)
    {
        var result = TranslateLambda(lambda, source);
        if (result.Type != typeof(bool))
        {
            throw TranslationErrors.Untranslatable(lambda, "the predicate does not produce a boolean value.");
        }

        return result;
    }

    /// <summary>Translates an expression without lambda parameters (Skip/Take counts, constants, parameters).</summary>
    public SqlExpression TranslateStandalone(Expression expression) => Sql.ApplyDefaultTypeMapping(Translate(expression));

    private SqlExpression Translate(Expression expression)
        => expression switch
        {
            ConstantExpression constant => new SqlConstantExpression(constant.Value, constant.Type, null),
            QueryParameterExpression parameter => Sql.Parameter(parameter.Name, parameter.Type, null, IsNullableType(parameter.Type)),
            MemberExpression member => TranslateMember(member),
            BinaryExpression binary => TranslateBinary(binary),
            UnaryExpression unary => TranslateUnary(unary),
            MethodCallExpression call => TranslateMethodCall(call),
            ConditionalExpression conditional => TranslateConditional(conditional),
            ParameterExpression parameter when _scope.ContainsKey(parameter)
                => throw TranslationErrors.NotImplemented("using a whole entity as a value in an expression (e.g. comparing entities)", "QRY-2"),
            _ => throw TranslationErrors.Untranslatable(expression, $"expressions of kind '{expression.NodeType}' are not supported."),
        };

    // ------------------------------------------------------------------ members

    private SqlExpression TranslateMember(MemberExpression member)
    {
        if (TryBindProperty(member, out var column))
        {
            return column;
        }

        if (member.Expression is not null)
        {
            var instance = Translate(member.Expression);
            foreach (var translator in _context.Provider.MemberTranslators)
            {
                if (translator.Translate(instance, member.Member, member.Type, Sql) is { } translated)
                {
                    return translated;
                }
            }

            if (member.Member.Name == nameof(Nullable<int>.Value) && Nullable.GetUnderlyingType(member.Expression.Type) is not null)
            {
                return instance;
            }

            if (member.Member.Name == nameof(Nullable<int>.HasValue) && Nullable.GetUnderlyingType(member.Expression.Type) is not null)
            {
                return Sql.IsNotNull(instance);
            }
        }

        throw TranslationErrors.Untranslatable(member, $"the member '{member.Member.DeclaringType?.Name}.{member.Member.Name}' has no SQL translation.");
    }

    /// <summary>Binds <c>e.Prop</c> and <c>e.Complex.Prop</c> chains rooted at an entity parameter to columns.</summary>
    private bool TryBindProperty(MemberExpression member, out SqlExpression column)
    {
        column = null!;
        var path = new List<string>();
        Expression? current = member;
        while (current is MemberExpression m)
        {
            path.Add(m.Member.Name);
            current = m.Expression;
        }

        if (current is not ParameterExpression parameter || !_scope.TryGetValue(parameter, out var source))
        {
            return false;
        }

        path.Reverse();
        ITypeBase type = source.EntityType;
        var nullable = false;
        for (var i = 0; i < path.Count; i++)
        {
            var name = path[i];
            var isLast = i == path.Count - 1;
            if (type.FindProperty(name) is { } property)
            {
                if (!isLast)
                {
                    return false;
                }

                column = new ColumnExpression(property.ColumnName, source.TableAlias, property.ClrType, property.TypeMapping, property.IsNullable || nullable);
                return true;
            }

            if (type.FindComplexProperty(name) is { } complex)
            {
                if (isLast)
                {
                    throw TranslationErrors.NotImplemented("using a whole complex type as a value in a query (compare its members instead)", "VAL-1");
                }

                nullable |= complex.IsNullable;
                type = complex.ComplexType;
                continue;
            }

            if (type is IEntityType entityType && entityType.FindNavigation(name) is not null)
            {
                throw TranslationErrors.NotImplemented($"navigations in queries ('{entityType.DisplayName}.{name}')", "REL-2");
            }

            throw TranslationErrors.Untranslatable(
                member,
                $"'{type.DisplayName}.{name}' is not a mapped property.",
                "Only mapped properties can be used in queries; unmapped ([NotMapped]/Ignore) and computed C# properties are evaluated on the client only in the final projection.");
        }

        return false;
    }

    // ------------------------------------------------------------------ operators

    private SqlExpression TranslateBinary(BinaryExpression binary)
    {
        if (binary.NodeType == ExpressionType.Coalesce)
        {
            var left = Translate(binary.Left);
            var right = Translate(binary.Right);
            var (l, r) = (Sql.ApplyTypeMapping(left, right.TypeMapping), Sql.ApplyTypeMapping(right, left.TypeMapping));
            return Sql.Function("COALESCE", [l, r], binary.Type, l.TypeMapping ?? r.TypeMapping);
        }

        var (leftOperand, rightOperand) = UnwrapEnumConversions(binary.Left, binary.Right);
        var leftSql = Translate(leftOperand);
        var rightSql = Translate(rightOperand);

        return binary.NodeType switch
        {
            ExpressionType.Equal => Equal(leftSql, rightSql),
            ExpressionType.NotEqual => NotEqual(leftSql, rightSql),
            ExpressionType.GreaterThan => Sql.GreaterThan(leftSql, rightSql),
            ExpressionType.GreaterThanOrEqual => Sql.GreaterThanOrEqual(leftSql, rightSql),
            ExpressionType.LessThan => Sql.LessThan(leftSql, rightSql),
            ExpressionType.LessThanOrEqual => Sql.LessThanOrEqual(leftSql, rightSql),
            ExpressionType.AndAlso => Sql.AndAlso(leftSql, rightSql),
            ExpressionType.OrElse => Sql.OrElse(leftSql, rightSql),
            ExpressionType.And when binary.Type == typeof(bool) => Sql.AndAlso(leftSql, rightSql),
            ExpressionType.Or when binary.Type == typeof(bool) => Sql.OrElse(leftSql, rightSql),
            ExpressionType.Add or ExpressionType.AddChecked => Sql.MakeBinary(SqlBinaryOperator.Add, leftSql, rightSql, binary.Type),
            ExpressionType.Subtract or ExpressionType.SubtractChecked => Sql.MakeBinary(SqlBinaryOperator.Subtract, leftSql, rightSql, binary.Type),
            ExpressionType.Multiply or ExpressionType.MultiplyChecked => Sql.MakeBinary(SqlBinaryOperator.Multiply, leftSql, rightSql, binary.Type),
            ExpressionType.Divide => Sql.MakeBinary(SqlBinaryOperator.Divide, leftSql, rightSql, binary.Type),
            ExpressionType.Modulo => Sql.MakeBinary(SqlBinaryOperator.Modulo, leftSql, rightSql, binary.Type),
            ExpressionType.And => Sql.MakeBinary(SqlBinaryOperator.BitwiseAnd, leftSql, rightSql, binary.Type),
            ExpressionType.Or => Sql.MakeBinary(SqlBinaryOperator.BitwiseOr, leftSql, rightSql, binary.Type),
            ExpressionType.ExclusiveOr => Sql.MakeBinary(SqlBinaryOperator.ExclusiveOr, leftSql, rightSql, binary.Type),
            _ => throw TranslationErrors.Untranslatable(binary, $"the operator '{binary.NodeType}' is not supported."),
        };
    }

    /// <summary>
    /// C# compiles <c>o.Status == OrderStatus.Paid</c> as <c>(int)o.Status == 2</c>. Undo that so the comparison uses
    /// the enum property's mapping (and its converter, e.g. enum-to-string).
    /// </summary>
    private static (Expression Left, Expression Right) UnwrapEnumConversions(Expression left, Expression right)
    {
        if (UnwrapEnum(left) is { } leftEnum)
        {
            if (UnwrapEnum(right) is { } rightEnum)
            {
                return (leftEnum, rightEnum);
            }

            if (right is ConstantExpression constant)
            {
                return (leftEnum, ToEnumConstant(constant, leftEnum.Type));
            }
        }
        else if (UnwrapEnum(right) is { } rightEnum2 && left is ConstantExpression leftConstant)
        {
            return (ToEnumConstant(leftConstant, rightEnum2.Type), rightEnum2);
        }

        return (left, right);
    }

    private static Expression? UnwrapEnum(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Convert } convert
           && (Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type).IsEnum
            ? convert.Operand
            : null;

    private static ConstantExpression ToEnumConstant(ConstantExpression constant, Type enumType)
    {
        var underlying = Nullable.GetUnderlyingType(enumType) ?? enumType;
        return Expression.Constant(constant.Value is null ? null : Enum.ToObject(underlying, constant.Value), enumType);
    }

    private SqlExpression TranslateUnary(UnaryExpression unary)
    {
        switch (unary.NodeType)
        {
            case ExpressionType.Not when unary.Type == typeof(bool) || unary.Type == typeof(bool?):
                return Sql.Not(Translate(unary.Operand));
            case ExpressionType.Not:
                return new SqlUnaryExpression(SqlUnaryOperator.BitwiseNot, Translate(unary.Operand), unary.Type, null);
            case ExpressionType.Negate or ExpressionType.NegateChecked:
                return Sql.Negate(Translate(unary.Operand));
            case ExpressionType.UnaryPlus or ExpressionType.Quote:
                return Translate(unary.Operand);
            case ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs:
                return TranslateConvert(unary);
            default:
                throw TranslationErrors.Untranslatable(unary, $"the operator '{unary.NodeType}' is not supported.");
        }
    }

    private SqlExpression TranslateConvert(UnaryExpression convert)
    {
        var operand = Translate(convert.Operand);
        var from = Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type;
        var to = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;

        // Nullable lifting, boxing and enum <-> underlying conversions do not change the stored value.
        if (from == to || to == typeof(object) || to.IsAssignableFrom(from)
            || (from.IsEnum && Enum.GetUnderlyingType(from) == to) || (to.IsEnum && Enum.GetUnderlyingType(to) == from))
        {
            return operand;
        }

        if (operand.TypeMapping?.Converter is not null)
        {
            throw TranslationErrors.Untranslatable(convert, $"a value-converted property ('{from.Name}') cannot be cast to '{to.Name}' in SQL.");
        }

        var mapping = _context.SqlFactory.TypeMappingSource.FindMapping(to)
                      ?? throw TranslationErrors.Untranslatable(convert, $"there is no store type for '{to.Name}'.");
        return Sql.Convert(operand, convert.Type, mapping);
    }

    private SqlExpression TranslateConditional(ConditionalExpression conditional)
    {
        var test = Translate(conditional.Test);
        var ifTrue = Translate(conditional.IfTrue);
        var ifFalse = Translate(conditional.IfFalse);
        var mapping = ifTrue.TypeMapping ?? ifFalse.TypeMapping;
        return Sql.Case([new CaseWhenClause(test, Sql.ApplyTypeMapping(ifTrue, mapping))], Sql.ApplyTypeMapping(ifFalse, mapping));
    }

    private SqlExpression TranslateMethodCall(MethodCallExpression call)
    {
        var instance = call.Object is null ? null : Translate(call.Object);
        var arguments = new SqlExpression[call.Arguments.Count];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = Translate(call.Arguments[i]);
        }

        foreach (var translator in _context.Provider.MethodTranslators)
        {
            if (translator.Translate(instance, call.Method, arguments, Sql) is { } translated)
            {
                return translated;
            }
        }

        foreach (var translator in CoreMethodTranslators.All)
        {
            if (translator.Translate(instance, call.Method, arguments, Sql) is { } translated)
            {
                return translated;
            }
        }

        if (call.Method.Name == nameof(object.Equals) && call.Method.ReturnType == typeof(bool))
        {
            if (instance is not null && arguments.Length == 1)
            {
                return Equal(instance, arguments[0]);
            }

            if (instance is null && arguments.Length == 2)
            {
                return Equal(arguments[0], arguments[1]);
            }
        }

        throw TranslationErrors.Untranslatable(
            call,
            $"the method '{call.Method.DeclaringType?.Name}.{call.Method.Name}' has no SQL translation.",
            "Call it on values computed before the query (they are sent as parameters), or move it to the final Select projection.");
    }

    // ------------------------------------------------------------------ null semantics (QRY-7)

    private SqlExpression Equal(SqlExpression left, SqlExpression right)
    {
        if (IsNullConstant(right))
        {
            return Sql.IsNull(left);
        }

        if (IsNullConstant(left))
        {
            return Sql.IsNull(right);
        }

        var equal = Sql.Equal(left, right);
        if (!IsNullable(left) || !IsNullable(right))
        {
            return equal;
        }

        // C#: null == null is true. SQL: NULL = NULL is unknown.
        return Sql.OrElse(equal, Sql.AndAlso(Sql.IsNull(equal.Left), Sql.IsNull(equal.Right)));
    }

    private SqlExpression NotEqual(SqlExpression left, SqlExpression right)
    {
        if (IsNullConstant(right))
        {
            return Sql.IsNotNull(left);
        }

        if (IsNullConstant(left))
        {
            return Sql.IsNotNull(right);
        }

        var notEqual = Sql.NotEqual(left, right);
        var leftNullable = IsNullable(left);
        var rightNullable = IsNullable(right);
        if (!leftNullable && !rightNullable)
        {
            return notEqual;
        }

        if (leftNullable && rightNullable)
        {
            // (a <> b OR a IS NULL OR b IS NULL) AND (a IS NOT NULL OR b IS NOT NULL)
            return Sql.AndAlso(
                Sql.OrElse(Sql.OrElse(notEqual, Sql.IsNull(notEqual.Left)), Sql.IsNull(notEqual.Right)),
                Sql.OrElse(Sql.IsNotNull(notEqual.Left), Sql.IsNotNull(notEqual.Right)));
        }

        // C#: a != b is true when only one side is null.
        return Sql.OrElse(notEqual, Sql.IsNull(leftNullable ? notEqual.Left : notEqual.Right));
    }

    private static bool IsNullConstant(SqlExpression expression) => expression is SqlConstantExpression { Value: null };

    internal static bool IsNullable(SqlExpression expression)
        => expression switch
        {
            ColumnExpression column => column.IsNullable,
            SqlParameterExpression parameter => parameter.IsNullable,
            SqlConstantExpression constant => constant.Value is null,
            SqlBinaryExpression { IsCondition: false } binary => IsNullable(binary.Left) || IsNullable(binary.Right),
            SqlBinaryExpression => false,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull } => false,
            SqlUnaryExpression unary => IsNullable(unary.Operand),
            SqlFunctionExpression function => function.IsNullable,
            LikeExpression or InExpression or ExistsExpression => false,
            _ => true,
        };

    private static bool IsNullableType(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
}

/// <summary>Method translators that apply to every provider.</summary>
internal static class CoreMethodTranslators
{
    public static readonly Providers.IMethodCallTranslator[] All = [new LikeTranslator()];

    private sealed class LikeTranslator : Providers.IMethodCallTranslator
    {
        public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory sqlExpressionFactory)
        {
            if (method.DeclaringType != typeof(MicroFunctions) || method.Name != nameof(MicroFunctions.Like))
            {
                return null;
            }

            return sqlExpressionFactory.Like(arguments[0], arguments[1], arguments.Count > 2 ? arguments[2] : null);
        }
    }
}
