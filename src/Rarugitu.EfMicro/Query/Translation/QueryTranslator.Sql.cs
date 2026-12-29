using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Scalar translation: a C# expression over bindings becomes a SQL expression. Members map to columns (including
/// complex type members and navigations), captured values are <see cref="QueryParameterExpression"/>s, methods go
/// through the provider's translators, and C# null semantics are applied to comparisons and negation (QRY-7).
/// </summary>
internal sealed partial class QueryTranslator
{
    /// <summary>Translates a predicate (a boolean expression usable in WHERE/ON/HAVING).</summary>
    internal SqlExpression TranslatePredicate(Expression body)
    {
        var sql = TranslateSql(body);
        if (sql.Type != typeof(bool) && sql.Type != typeof(bool?))
        {
            throw TranslationErrors.Untranslatable(body, "the predicate does not produce a boolean value.");
        }

        return AsCondition(sql);
    }

    /// <summary>
    /// A boolean value used as a condition. Value-converted booleans (e.g. stored as 0/1 integers) are compared with the
    /// converted <see langword="true"/>; other boolean values are left to the provider (SQL Server adds <c>= CAST(1 AS bit)</c>).
    /// </summary>
    private SqlExpression AsCondition(SqlExpression sql)
    {
        if (sql.TypeMapping is { Converter: not null } mapping && mapping.ProviderClrType != typeof(bool)
            && (sql.Type == typeof(bool) || sql.Type == typeof(bool?)))
        {
            return Sql.Equal(sql, new SqlConstantExpression(true, typeof(bool), mapping));
        }

        return sql;
    }

    /// <summary>Whether <paramref name="sql"/> is a predicate (a comparison, AND/OR/NOT, LIKE, IN, EXISTS, IS NULL).</summary>
    internal static bool IsPredicate(SqlExpression sql)
        => sql switch
        {
            SqlBinaryExpression binary => binary.IsCondition,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not } not => IsPredicate(not.Operand),
            SqlUnaryExpression unary => unary.IsCondition,
            LikeExpression or InExpression or ExistsExpression => true,
            _ => false,
        };

    /// <summary>
    /// A predicate used as a value (a projection, an ORDER BY or GROUP BY key, a CASE result, an operand of a comparison).
    /// A C# <see cref="bool"/> is never null, but a SQL predicate over a NULL is unknown: it reads as <c>false</c> (QRY-7),
    /// as <c>COALESCE(p, FALSE)</c>, or <c>CASE WHEN p THEN 1 ELSE 0 END</c> where predicates are not values (SQL Server).
    /// </summary>
    internal SqlExpression AsValue(SqlExpression sql)
    {
        if (sql.Type != typeof(bool) || !IsPredicate(sql) || !SqlNullability.IsNullable(sql))
        {
            return sql;
        }

        var @false = new SqlConstantExpression(false, typeof(bool), Sql.BoolTypeMapping);
        return _context.Provider.SupportsBooleanPredicatesInProjection
            ? Sql.Function("COALESCE", [sql, @false], typeof(bool), Sql.BoolTypeMapping, isNullable: false)
            : Sql.Case([new CaseWhenClause(sql, new SqlConstantExpression(true, typeof(bool), Sql.BoolTypeMapping))], @false);
    }

    /// <summary>
    /// Operands of a comparison of two booleans. Predicates are compared as values (unknown reads as false), and a
    /// value-converted boolean (e.g. stored as 0/1) meeting a boolean of another store type is compared as a predicate
    /// (<c>x = 1</c>), so both sides have the same store type (VAL-5).
    /// </summary>
    private (SqlExpression Left, SqlExpression Right) BooleanOperands(SqlExpression left, SqlExpression right)
    {
        if (!IsBooleanType(left.Type) || !IsBooleanType(right.Type))
        {
            return (left, right);
        }

        var differentStoreTypes = left.TypeMapping is { } l && right.TypeMapping is { } r && (IsConvertedBoolean(l) || IsConvertedBoolean(r)) && !ReferenceEquals(l.Converter, r.Converter);
        if (!differentStoreTypes && !IsPredicate(left) && !IsPredicate(right))
        {
            return (left, right);
        }

        return (Operand(left), Operand(right));

        SqlExpression Operand(SqlExpression operand)
        {
            if (!IsPredicate(operand) && operand.TypeMapping is { } mapping && IsConvertedBoolean(mapping))
            {
                operand = operand.Type == typeof(bool?) ? IsTrueOrNull(operand) : AsCondition(operand);
            }

            return AsValue(operand);
        }
    }

    /// <summary>A value-converted <c>bool?</c> as <c>x = 1</c>, typed <c>bool?</c>, so that it keeps its NULL as a value.</summary>
    private SqlBinaryExpression IsTrueOrNull(SqlExpression converted)
    {
        var isTrue = (SqlBinaryExpression)AsCondition(converted);
        return new SqlBinaryExpression(isTrue.OperatorType, isTrue.Left, isTrue.Right, typeof(bool?), isTrue.TypeMapping);
    }

    /// <summary>
    /// C#'s lifted <c>bool? ^ bool?</c>: null when an operand is null, as SQL's <c>&lt;&gt;</c>. The predicate is typed
    /// <c>bool?</c>, so as a value it keeps its NULL (it is not read as false like a <c>bool</c> predicate).
    /// </summary>
    private SqlExpression LiftedNotEqual(SqlExpression left, SqlExpression right)
    {
        (left, right) = BooleanOperands(left, right);
        var notEqual = Sql.NotEqual(left, right);
        return new SqlBinaryExpression(notEqual.OperatorType, notEqual.Left, notEqual.Right, typeof(bool?), notEqual.TypeMapping);
    }

    private static bool IsEnumStoredAsText(SqlExpression sql)
        => sql.TypeMapping?.Converter is { } converter
           && (Nullable.GetUnderlyingType(converter.ModelClrType) ?? converter.ModelClrType).IsEnum
           && converter.ProviderClrType == typeof(string);

    private static bool IsBooleanType(Type type) => type == typeof(bool) || type == typeof(bool?);

    /// <summary>Whether <paramref name="sql"/> is a value-converted column or value stored as something other than an integer.</summary>
    private static bool IsStoredAsNonInteger(SqlExpression sql)
        => sql.TypeMapping?.Converter is { } converter
           && (Nullable.GetUnderlyingType(converter.ProviderClrType) ?? converter.ProviderClrType) is var provider
           && provider != typeof(int) && provider != typeof(long) && provider != typeof(short) && provider != typeof(byte)
           && provider != typeof(sbyte) && provider != typeof(ushort) && provider != typeof(uint) && provider != typeof(ulong);

    private static bool IsConvertedBoolean(Storage.TypeMapping mapping) => mapping.Converter is not null && mapping.ProviderClrType != typeof(bool);

    /// <summary>Translates <paramref name="expression"/> to SQL or throws a QRY-8 error.</summary>
    internal SqlExpression TranslateSql(Expression expression)
    {
        switch (expression)
        {
            case ScalarBinding scalar:
                return scalar.Sql;
            case ConstantExpression constant:
                return constant.Value is System.Collections.IEnumerable and not string and not byte[]
                    ? throw TranslationErrors.Untranslatable(expression, "a collection cannot be used as a value.", "Use it with Contains.")
                    : new SqlConstantExpression(constant.Value, constant.Type, null);
            case QueryParameterExpression parameter:
                return Sql.Parameter(parameter.Name, parameter.Type, null, IsNullableType(parameter.Type));
            case MemberExpression member:
                return TranslateMember(member);
            case BinaryExpression binary:
                return TranslateBinary(binary);
            case UnaryExpression unary:
                return TranslateUnary(unary);
            case MethodCallExpression call:
                return TranslateMethodCall(call);
            case ConditionalExpression conditional:
                return TranslateConditional(conditional);
            case TypeBinaryExpression { NodeType: ExpressionType.TypeIs } typeIs
                when typeIs.TypeOperand.IsAssignableFrom(typeIs.Expression.Type) && ResolveOperand(typeIs.Expression) is EntityBinding tested:
                // Entity types have no hierarchy: "is" only tests for null.
                return tested.IsNullable
                    ? Negate(StructuralEquality(tested, Expression.Constant(null, tested.Type), expression))
                    : Sql.Constant(true, typeof(bool), Sql.BoolTypeMapping);
            case NewExpression @new when IsLiteral(@new):
                return new SqlConstantExpression(Evaluate(@new), @new.Type, null);
            case EntityBinding or ComplexBinding:
                throw TranslationErrors.Untranslatable(
                    expression,
                    "a whole entity or complex value cannot be used as a SQL value here.",
                    "Compare it with == / != (keys and members are compared), or use its properties.");
            case CollectionBinding or CollectionNavigationBinding or GroupJoinBinding or GroupingBinding:
                throw TranslationErrors.Untranslatable(
                    expression,
                    "a collection cannot be used as a value here.",
                    "Use an aggregate (Any, Count, Sum, ...) or project it with ToList() in the final Select.");
            case ParameterExpression parameter:
                throw TranslationErrors.Untranslatable(expression, $"the lambda parameter '{parameter.Name}' is not bound to the query.");
            default:
                throw TranslationErrors.Untranslatable(expression, $"expressions of kind '{expression.NodeType}' are not supported.");
        }
    }

    /// <summary>Translates <paramref name="expression"/>, or returns <see langword="false"/> and the reason it has no translation.</summary>
    private bool TryTranslateSql(Expression expression, out SqlExpression? sql, out string? reason)
    {
        using var attempt = TranslationErrors.Attempt();
        try
        {
            sql = TranslateSql(expression);
            reason = null;
            return true;
        }
        catch (InvalidOperationException e) when (e is not QueryInternalException)
        {
            sql = null;
            reason = e.Message;
            return false;
        }
    }

    private static bool IsLiteral(Expression expression)
        => expression switch
        {
            ConstantExpression => true,
            NewExpression @new => @new.Arguments.All(IsLiteral),
            UnaryExpression { NodeType: ExpressionType.Convert, Method: null } convert => IsLiteral(convert.Operand),
            _ => false,
        };

    private static object? Evaluate(Expression expression)
        => Expression.Lambda<Func<object?>>(Expression.Convert(expression, typeof(object)))
            .Compile(preferInterpretation: true)();

    // ------------------------------------------------------------------ binding resolution

    /// <summary>
    /// Resolves member accesses over bindings structurally: <c>x.Prop</c> on an entity becomes its column, a member of an
    /// anonymous/DTO projection becomes the expression assigned to it, a reference navigation becomes a join.
    /// Returns the input when nothing resolves.
    /// </summary>
    internal Expression Resolve(Expression expression)
    {
        switch (expression)
        {
            case MemberExpression { Expression: not null } member when IsScalarType(member.Type) && FindUncorrelatedSingleResult(member) is { } single:
                return TranslateSingleResultValue(member, single);

            case MemberExpression { Expression: not null } member:
            {
                var instance = Resolve(member.Expression);
                return BindMember(instance, member.Member, member) ?? (ReferenceEquals(instance, member.Expression) ? member : member.Update(instance));
            }

            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert
                when Resolve(convert.Operand) is BindingExpression binding && convert.Type.IsAssignableFrom(binding.Type):
                return binding;

            case MethodCallExpression call when IsSequenceOperator(call.Method) && IsSingleResultOperator(call.Method.Name) && !IsScalarType(call.Type):
                return TranslateSingleResultReference(call);

            default:
                return expression;
        }
    }

    private static bool IsSingleResultOperator(string name)
        => name is nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
            or nameof(Queryable.Last) or nameof(Queryable.LastOrDefault) or nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault);

    /// <summary>Whether values of <paramref name="type"/> are scalars (not entities, complex values or anonymous types).</summary>
    private bool IsScalarType(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsPrimitive || underlying.IsEnum || underlying == typeof(string) || underlying == typeof(decimal)
               || underlying == typeof(byte[]) || _context.SqlFactory.TypeMappingSource.FindMapping(underlying) is not null;
    }

    private Expression? BindMember(Expression instance, MemberInfo member, Expression origin)
    {
        switch (instance)
        {
            case EntityBinding entity:
                return BindEntityMember(entity, member.Name, origin);

            case ComplexBinding complex:
            {
                if (complex.ComplexType.FindProperty(member.Name) is { } property)
                {
                    return new ScalarBinding(complex.Columns[property], property.ClrType);
                }

                if (complex.ComplexType.FindComplexProperty(member.Name) is { } nested)
                {
                    return new ComplexBinding(nested, complex.Columns, complex.IsNullable || nested.IsNullable);
                }

                // An optional struct (Size? Opt): Opt.HasValue is "some column is not NULL" (as Opt != null); Opt.Value
                // is the struct, whose members read the same columns.
                if (Nullable.GetUnderlyingType(complex.Type) is { } structType && member.DeclaringType == complex.Type)
                {
                    switch (member.Name)
                    {
                        case nameof(Nullable<int>.HasValue):
                            return new ScalarBinding(Sql.Not(StructuralEquality(complex, Expression.Constant(null, complex.Type), origin)), typeof(bool));
                        case nameof(Nullable<int>.Value):
                            return new ComplexBinding(complex.ComplexProperty, complex.Columns, complex.IsNullable, structType);
                    }
                }

                throw TranslationErrors.Untranslatable(origin, $"'{complex.ComplexType.DisplayName}.{member.Name}' is not a mapped property.");
            }

            case NewExpression @new:
                return ConstructedObject.FindArgument(@new, member);

            case MemberInitExpression init:
            {
                foreach (var binding in init.Bindings)
                {
                    if (binding is MemberAssignment assignment && SameMember(assignment.Member, member))
                    {
                        return assignment.Expression;
                    }
                }

                return BindMember(init.NewExpression, member, origin);
            }

            case ConditionalExpression optional when IsOptionalElement(optional, out _):
                return BindMember(optional.IfTrue, member, origin);

            case GroupingBinding grouping when member.Name == "Key":
                return grouping.Key;

            case ScalarBinding scalar when member.Name == nameof(Nullable<int>.Value) && Nullable.GetUnderlyingType(scalar.Type) is not null:
                return new ScalarBinding(scalar.Sql, Nullable.GetUnderlyingType(scalar.Type)!);

            default:
                return null;
        }
    }

    internal static bool SameMember(MemberInfo a, MemberInfo b)
        => a == b || (a.Name == b.Name && (a.DeclaringType == b.DeclaringType || a is MethodInfo || b is MethodInfo
                                            || a.DeclaringType?.IsAssignableFrom(b.DeclaringType) == true
                                            || b.DeclaringType?.IsAssignableFrom(a.DeclaringType) == true));

    private Expression BindEntityMember(EntityBinding entity, string name, Expression origin)
    {
        var entityType = entity.EntityType;
        if (entityType.FindProperty(name) is { } property)
        {
            return new ScalarBinding(entity.Columns[property], property.ClrType);
        }

        if (entityType.FindComplexProperty(name) is { } complex)
        {
            return new ComplexBinding(complex, entity.Columns, entity.IsNullable || complex.IsNullable);
        }

        if (entityType.FindNavigation(name) is { } navigation)
        {
            return navigation.IsCollection
                ? new CollectionNavigationBinding(entity, navigation)
                : BindReferenceNavigation(entity, navigation);
        }

        throw TranslationErrors.Untranslatable(
            origin,
            $"'{entityType.DisplayName}.{name}' is not a mapped property.",
            "Only mapped properties can be used in queries; read unmapped ([NotMapped]/Ignore) and computed C# properties from the loaded rows (after ToListAsync()).");
    }

    // ------------------------------------------------------------------ members

    private SqlExpression TranslateMember(MemberExpression member)
    {
        if (member.Expression is not null)
        {
            // collection.Count / array.Length over a navigation or subquery.
            if (member.Member.Name is "Count" or "Length" && IsSequenceType(member.Expression.Type) && IsCountableCollection(member.Expression))
            {
                return ToScalarSql(CountRows(TranslateSequence(member.Expression), isLong: false), member);
            }

            var resolved = Resolve(member);
            if (!ReferenceEquals(resolved, member))
            {
                return TranslateSql(resolved);
            }

            if (TranslateTimeSpanTotal(member) is { } total)
            {
                return total;
            }

            ThrowIfUnknownMember(member);

            var declaringType = member.Expression.Type;
            if (Nullable.GetUnderlyingType(declaringType) is not null)
            {
                var operand = TranslateSql(member.Expression);
                switch (member.Member.Name)
                {
                    case nameof(Nullable<int>.Value):
                        return operand;
                    case nameof(Nullable<int>.HasValue):
                        return Sql.IsNotNull(operand);
                }
            }

            var instance = TranslateSql(member.Expression);
            if (TranslateMemberCall(instance, member.Member, member.Type) is { } translated)
            {
                return translated;
            }
        }
        else if (TranslateMemberCall(null, member.Member, member.Type) is { } translatedStatic)
        {
            return translatedStatic;
        }

        throw TranslationErrors.Untranslatable(
            member,
            $"the member '{member.Member.DeclaringType?.Name}.{member.Member.Name}' has no SQL translation.",
            "Use it on a value computed before the query (it is sent as a parameter), or on the loaded rows (after ToListAsync()).");
    }

    /// <summary>
    /// Reports a member of an object that the query constructs whose value is not known (<see cref="ConstructedObject"/>):
    /// taking a constructor argument for it could silently filter or sort by another value. The expression is resolved.
    /// </summary>
    private void ThrowIfUnknownMember(Expression expression)
    {
        if (expression is MemberExpression { Expression: { } instance, Member: var member } && ConstructedType(StripConvert(instance)) is { } type)
        {
            throw TranslationErrors.Untranslatable(
                expression,
                $"the value of '{type.Name}.{member.Name}' is not known, because the query does not set it and the constructor of '{type.Name}' can change its arguments. "
                + $"Use a positional record that does not declare '{member.Name}' itself, an anonymous type, or an object initializer: new {type.Name} {{ {member.Name} = ... }}."
                + ConstructedObject.TrimmingHint(type));
        }
    }

    /// <summary>Reports an object in a key or comparison whose value is not that of its constructor's arguments (<see cref="ConstructedObject"/>).</summary>
    private void ThrowIfUnknownObject(Expression projection, Expression origin)
    {
        switch (projection)
        {
            case NewExpression @new:
                if (!ConstructedObject.IsKnownByArguments(@new))
                {
                    var name = @new.Type.Name;
                    throw TranslationErrors.Untranslatable(
                        origin,
                        $"the value of 'new {name}(...)' is not known, because the constructor of '{name}' can change its arguments. "
                        + (IsScalarType(@new.Type)
                            ? "Use the values it is made of."
                            : "Use a positional record that does not declare its properties itself, an anonymous type, or an object initializer." + ConstructedObject.TrimmingHint(@new.Type)));
                }

                foreach (var argument in @new.Arguments)
                {
                    ThrowIfUnknownObject(argument, origin);
                }

                break;
            case MemberInitExpression init:
                ThrowIfUnknownObject(init.NewExpression, origin);
                foreach (var binding in init.Bindings.OfType<MemberAssignment>())
                {
                    ThrowIfUnknownObject(binding.Expression, origin);
                }

                break;
            case UnaryExpression { NodeType: ExpressionType.Convert } convert:
                ThrowIfUnknownObject(convert.Operand, origin);
                break;
            case ConditionalExpression optional when IsOptionalElement(optional, out _):
                ThrowIfUnknownObject(optional.IfTrue, origin);
                break;
            default:
                ThrowIfUnknownMember(projection);
                break;
        }
    }

    /// <summary>The type of an object that the query constructs, except a value that SQL may have a translation for.</summary>
    private Type? ConstructedType(Expression expression)
        => expression switch
        {
            NewExpression or MemberInitExpression when !IsScalarType(expression.Type) => expression.Type,
            ConditionalExpression optional when IsOptionalElement(optional, out _) => ConstructedType(optional.IfTrue),
            _ => null,
        };

    /// <summary>
    /// A collection of the query whose <c>Count</c>/<c>Length</c> is a subquery: <c>c.Orders</c>, <c>c.Orders.ToList()</c>,
    /// <c>c.Orders.Where(...).ToList()</c>, <c>c.Orders.ToArray()</c> (of <see cref="List{T}"/>).
    /// </summary>
    private bool IsCountableCollection(Expression expression)
        => expression is MethodCallExpression { Object: { } list } copy && CopiesCollection(copy)
            ? IsCountableCollection(list)
            : expression is MethodCallExpression { Method.Name: nameof(Enumerable.ToList) or nameof(Enumerable.ToArray), Arguments.Count: 1 } call && IsSequenceOperator(call.Method)
            ? IsCollectionChain(call)
            : Resolve(expression) is CollectionNavigationBinding or GroupJoinBinding or CollectionBinding { Terminal: null };

    private SqlExpression? TranslateMemberCall(SqlExpression? instance, MemberInfo member, Type returnType)
    {
        if (instance?.TypeMapping?.Converter is not null)
        {
            return null;
        }

        foreach (var translator in _context.Provider.MemberTranslators)
        {
            if (translator.Translate(instance, member, returnType, Sql) is { } translated)
            {
                return translated;
            }
        }

        return null;
    }

    private static bool IsSequenceType(Type type)
        => type != typeof(string) && type != typeof(byte[]) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    // ------------------------------------------------------------------ operators

    private SqlExpression TranslateBinary(BinaryExpression binary)
    {
        switch (binary.NodeType)
        {
            case ExpressionType.Coalesce:
            {
                var left = TranslateSql(binary.Left);
                var right = AsValue(TranslateSql(binary.Right));
                if (left.TypeMapping is { } stored && IsConvertedBoolean(stored) && right.TypeMapping is { Converter: null })
                {
                    left = IsTrueOrNull(left); // a boolean stored as 0/1 meets a boolean
                }

                right = InSameConversion(left, right, binary);
                var mapping = left.TypeMapping ?? right.TypeMapping;
                var (l, r) = (Sql.ApplyTypeMapping(left, mapping), TypedLiteral(Sql.ApplyTypeMapping(right, mapping)));
                return Sql.Function("COALESCE", [l, r], binary.Type, l.TypeMapping ?? r.TypeMapping, isNullable: SqlNullability.IsNullable(r));
            }

            case ExpressionType.Equal or ExpressionType.NotEqual:
            {
                var equal = TranslateEquality(binary.Left, binary.Right, binary);
                return binary.NodeType == ExpressionType.Equal ? equal : Negate(equal);
            }

            case ExpressionType.AndAlso or ExpressionType.And when binary.Type == typeof(bool):
                return Simplify(Sql.AndAlso(AsCondition(TranslateSql(binary.Left)), AsCondition(TranslateSql(binary.Right))));

            case ExpressionType.OrElse or ExpressionType.Or when binary.Type == typeof(bool):
                return Simplify(Sql.OrElse(AsCondition(TranslateSql(binary.Left)), AsCondition(TranslateSql(binary.Right))));

            case ExpressionType.And or ExpressionType.Or when binary.Type == typeof(bool?):
            {
                // C#'s lifted bool? & and | are SQL's three-valued AND and OR (null & false is false, null | true is
                // true, otherwise null): typed bool?, so as a value the predicate keeps its NULL.
                var left = AsCondition(TranslateSql(binary.Left));
                var right = AsCondition(TranslateSql(binary.Right));
                var logical = binary.NodeType == ExpressionType.And ? Sql.AndAlso(left, right) : Sql.OrElse(left, right);
                return new SqlBinaryExpression(logical.OperatorType, logical.Left, logical.Right, typeof(bool?), logical.TypeMapping);
            }

            case ExpressionType.ArrayIndex:
                throw TranslationErrors.Untranslatable(binary, "array indexing is not supported.");
        }

        SqlExpression leftSql, rightSql;
        if (binary.NodeType is ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual)
        {
            (leftSql, rightSql) = TranslateComparisonOperands(binary.Left, binary.Right);
        }
        else
        {
            leftSql = TranslateSql(binary.Left);
            rightSql = TranslateSql(binary.Right);
        }

        if (binary.NodeType is ExpressionType.Add && binary.Type == typeof(string))
        {
            return Concat(leftSql, rightSql, binary);
        }

        if (binary.NodeType is ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract or ExpressionType.SubtractChecked
            && IsDateArithmetic(binary))
        {
            return TranslateDateArithmetic(binary, leftSql, rightSql);
        }

        if (binary.NodeType is ExpressionType.And or ExpressionType.Or or ExpressionType.ExclusiveOr)
        {
            RequireIntegerStores(leftSql, rightSql, binary);
        }

        if (binary.NodeType is ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
            && (IsEnumStoredAsText(leftSql) || IsEnumStoredAsText(rightSql)))
        {
            throw TranslationErrors.Untranslatable(
                binary,
                "the enum is stored as text, so the database would compare the names alphabetically, not the enum values.",
                "Compare with == or Contains (e.g. new[] { Status.Paid, Status.Shipped }.Contains(o.Status)), or store the enum as a number.");
        }

        if (binary.NodeType is ExpressionType.Multiply or ExpressionType.Divide && (Is<TimeSpan>(binary.Left) || Is<TimeSpan>(binary.Right)))
        {
            throw TranslationErrors.Untranslatable(binary, "a TimeSpan cannot be multiplied or divided in SQL.", "Compute with span.TotalSeconds or another unit instead.");
        }

        if (binary.NodeType is ExpressionType.Modulo && (Is<double>(binary.Left) || Is<float>(binary.Left)))
        {
            throw TranslationErrors.Untranslatable(binary, "SQL has no remainder operator for floating-point numbers.", "Compute it as x - y * Math.Truncate(x / y).");
        }

        if (binary.NodeType is ExpressionType.Subtract && Is<TimeOnly>(binary.Left))
        {
            throw TranslationErrors.Untranslatable(binary, "the difference of two TimeOnly values counts forward across midnight in C#, but not in SQL.");
        }

        if (!IsBooleanType(leftSql.Type))
        {
            CheckSameConversion(leftSql, rightSql, binary);
        }

        return binary.NodeType switch
        {
            ExpressionType.GreaterThan => Sql.GreaterThan(leftSql, rightSql),
            ExpressionType.GreaterThanOrEqual => Sql.GreaterThanOrEqual(leftSql, rightSql),
            ExpressionType.LessThan => Sql.LessThan(leftSql, rightSql),
            ExpressionType.LessThanOrEqual => Sql.LessThanOrEqual(leftSql, rightSql),
            ExpressionType.Add or ExpressionType.AddChecked => Sql.MakeBinary(SqlBinaryOperator.Add, leftSql, rightSql, binary.Type),
            ExpressionType.Subtract or ExpressionType.SubtractChecked => Sql.MakeBinary(SqlBinaryOperator.Subtract, leftSql, rightSql, binary.Type),
            ExpressionType.Multiply or ExpressionType.MultiplyChecked => Sql.MakeBinary(SqlBinaryOperator.Multiply, leftSql, rightSql, binary.Type),
            ExpressionType.Divide => Sql.Divide(leftSql, rightSql, binary.Type),
            ExpressionType.Modulo => Sql.MakeBinary(SqlBinaryOperator.Modulo, leftSql, rightSql, binary.Type),
            ExpressionType.And => Sql.MakeBinary(SqlBinaryOperator.BitwiseAnd, leftSql, rightSql, binary.Type),
            ExpressionType.Or => Sql.MakeBinary(SqlBinaryOperator.BitwiseOr, leftSql, rightSql, binary.Type),
            ExpressionType.ExclusiveOr when binary.Type == typeof(bool) => Negate(Equal(leftSql, rightSql)),
            ExpressionType.ExclusiveOr when binary.Type == typeof(bool?) => LiftedNotEqual(leftSql, rightSql),
            ExpressionType.ExclusiveOr => Sql.MakeBinary(SqlBinaryOperator.ExclusiveOr, leftSql, rightSql, binary.Type),
            _ => throw TranslationErrors.Untranslatable(binary, $"the operator '{binary.NodeType}' is not supported."),
        };
    }

    private static bool Is<T>(Expression expression)
        where T : struct
        => (Nullable.GetUnderlyingType(expression.Type) ?? expression.Type) == typeof(T);

    /// <summary><c>DateTime ± TimeSpan</c>, <c>DateTime - DateTime</c>, <c>TimeSpan ± TimeSpan</c> (and the DateTimeOffset forms).</summary>
    private static bool IsDateArithmetic(BinaryExpression binary)
    {
        var left = Nullable.GetUnderlyingType(binary.Left.Type) ?? binary.Left.Type;
        var right = Nullable.GetUnderlyingType(binary.Right.Type) ?? binary.Right.Type;
        return (left == typeof(DateTime) || left == typeof(DateTimeOffset) || left == typeof(TimeSpan))
               && (right == typeof(TimeSpan) || right == left);
    }

    /// <summary>Date and time arithmetic in the database's interval type (Q-11), or a translation error where there is none.</summary>
    private SqlExpression TranslateDateArithmetic(BinaryExpression binary, SqlExpression left, SqlExpression right)
    {
        if (left.TypeMapping?.Converter is not null || right.TypeMapping?.Converter is not null)
        {
            throw TranslationErrors.Untranslatable(binary, "date and time arithmetic is not supported on value-converted properties.");
        }

        // A written or captured value has the store type of the column it is combined with.
        if (left.Type == right.Type || Nullable.GetUnderlyingType(left.Type) == right.Type || left.Type == Nullable.GetUnderlyingType(right.Type))
        {
            var mapping = left.TypeMapping ?? right.TypeMapping;
            (left, right) = (Sql.ApplyTypeMapping(left, mapping)!, Sql.ApplyTypeMapping(right, mapping)!);
        }

        var operatorType = binary.NodeType is ExpressionType.Add or ExpressionType.AddChecked ? SqlBinaryOperator.Add : SqlBinaryOperator.Subtract;
        return Sql.DateArithmetic(operatorType, left, right, binary.Type)
               ?? throw TranslationErrors.Untranslatable(
                   binary,
                   "the database has no interval type, so date and time arithmetic with TimeSpan values cannot be translated.",
                   (Nullable.GetUnderlyingType(binary.Type) ?? binary.Type) == typeof(TimeSpan)
                       ? "Use the difference in a unit instead: (a - b).TotalDays, TotalHours, TotalMinutes, TotalSeconds or TotalMilliseconds."
                       : "Use AddDays, AddHours, AddMinutes or AddSeconds instead (e.g. e.At.AddDays(1)).");
    }

    /// <summary>
    /// <c>span.TotalDays</c> (Hours, Minutes, Seconds, Milliseconds) as a double, for a TimeSpan value or a date difference
    /// <c>(a - b).TotalDays</c>, which is computed without an interval on databases that have none (SQL Server).
    /// </summary>
    private SqlExpression? TranslateTimeSpanTotal(MemberExpression member)
    {
        if (member.Expression is null || (Nullable.GetUnderlyingType(member.Expression.Type) ?? member.Expression.Type) != typeof(TimeSpan))
        {
            return null;
        }

        double? unitSeconds = member.Member.Name switch
        {
            nameof(TimeSpan.TotalDays) => 86400,
            nameof(TimeSpan.TotalHours) => 3600,
            nameof(TimeSpan.TotalMinutes) => 60,
            nameof(TimeSpan.TotalSeconds) => 1,
            nameof(TimeSpan.TotalMilliseconds) => 0.001,
            _ => null,
        };
        if (unitSeconds is not { } unit)
        {
            return null;
        }

        SqlExpression seconds;
        if (member.Expression is BinaryExpression { NodeType: ExpressionType.Subtract or ExpressionType.SubtractChecked } difference
            && (Nullable.GetUnderlyingType(difference.Left.Type) ?? difference.Left.Type) is var type && (type == typeof(DateTime) || type == typeof(DateTimeOffset))
            && (Nullable.GetUnderlyingType(difference.Right.Type) ?? difference.Right.Type) == type)
        {
            var (later, earlier) = (TranslateSql(difference.Left), TranslateSql(difference.Right));
            if (later.TypeMapping?.Converter is not null || earlier.TypeMapping?.Converter is not null)
            {
                throw TranslationErrors.Untranslatable(member, "date and time arithmetic is not supported on value-converted properties.");
            }

            seconds = Sql.DateDifferenceSeconds(later, earlier);
        }
        else
        {
            var span = TranslateSql(member.Expression);
            if (span.TypeMapping?.Converter is not null)
            {
                throw TranslationErrors.Untranslatable(member, $"'{member.Member.Name}' is not supported on a value-converted TimeSpan.");
            }

            seconds = Sql.IntervalSeconds(span);
        }

        return unit == 1
            ? seconds
            : Sql.MakeBinary(unit < 1 ? SqlBinaryOperator.Multiply : SqlBinaryOperator.Divide, seconds, Sql.Constant(unit < 1 ? 1000d : unit, typeof(double)), typeof(double));
    }

    /// <summary>String concatenation with C# semantics: a null operand counts as the empty string.</summary>
    private SqlExpression Concat(SqlExpression left, SqlExpression right, Expression origin)
        => Sql.Concat(TextOperand(left, origin), TextOperand(right, origin));

    private SqlExpression TextOperand(SqlExpression operand, Expression origin)
    {
        if (operand is SqlConstantExpression { Value: null })
        {
            return new SqlConstantExpression(string.Empty, typeof(string), null) { IsInline = true };
        }

        if (operand.Type != typeof(string))
        {
            operand = ToDisplayText(operand, origin);
        }

        return SqlNullability.IsNullable(operand)
            ? Sql.Function("COALESCE", [operand, new SqlConstantExpression(string.Empty, typeof(string), operand.TypeMapping) { IsInline = true }], typeof(string), operand.TypeMapping, isNullable: false)
            : operand;
    }

    /// <summary>
    /// A value as C# writes it in string concatenation and <c>ToString()</c> (Q-12): an enum by name, a bool as
    /// <c>True</c>/<c>False</c>, a char as itself; other values are cast to text. A null <c>bool?</c> or enum gives NULL.
    /// </summary>
    private SqlExpression ToDisplayText(SqlExpression operand, Expression origin)
    {
        if (operand is SqlConstantExpression { Value: { } value })
        {
            // A literal boxed to object (n.Name + '!'): format it by its own type.
            var valueType = value.GetType();
            if (valueType.IsEnum || valueType == typeof(bool) || valueType == typeof(char))
            {
                return new SqlConstantExpression(value.ToString(), typeof(string), null);
            }

            operand = operand.Type == valueType ? operand : new SqlConstantExpression(value, valueType, operand.TypeMapping);
        }

        var type = Nullable.GetUnderlyingType(operand.Type) ?? operand.Type;
        if (type.IsEnum)
        {
            return EnumName(operand, type, origin);
        }

        if (type == typeof(bool))
        {
            var condition = AsCondition(operand);
            var stringMapping = _context.SqlFactory.TypeMappingSource.GetMapping(typeof(string));
            var @true = new SqlConstantExpression("True", typeof(string), stringMapping) { IsInline = true };
            var @false = new SqlConstantExpression("False", typeof(string), stringMapping) { IsInline = true };
            return operand.Type == typeof(bool?)
                ? Sql.Case([new CaseWhenClause(condition, @true), new CaseWhenClause(Sql.Not(condition), @false)], null)
                : Sql.Case([new CaseWhenClause(condition, @true)], @false);
        }

        return Sql.ToText(operand);
    }

    /// <summary>
    /// The name of an enum value: an enum stored as its name is the column itself; one stored as its number is a CASE
    /// over the defined names (an undefined value gives its number, as in C#). [Flags] enums and other converters are
    /// translation errors.
    /// </summary>
    private SqlExpression EnumName(SqlExpression operand, Type enumType, Expression origin)
    {
        var stringMapping = _context.SqlFactory.TypeMappingSource.GetMapping(typeof(string));
        operand = Sql.ApplyDefaultTypeMapping(operand); // c ? Status.New : Status.Paid, a captured enum
        switch (operand.TypeMapping?.Converter)
        {
            case Metadata.Conventions.RuntimeConverters.EnumToStringConverter:
                return Sql.Convert(operand, typeof(string), stringMapping);
            case { StoresEnumNumber: true } when !enumType.IsDefined(typeof(FlagsAttribute), inherit: false):
            {
                var clauses = new List<CaseWhenClause>();
                var seen = new HashSet<object>();
                foreach (var value in Enum.GetValuesAsUnderlyingType(enumType))
                {
                    if (seen.Add(value) && Enum.GetName(enumType, value) is { } name)
                    {
                        clauses.Add(new CaseWhenClause(
                            new SqlConstantExpression(Enum.ToObject(enumType, value), enumType, operand.TypeMapping),
                            new SqlConstantExpression(name, typeof(string), stringMapping) { IsInline = true }));
                    }
                }

                return clauses.Count == 0
                    ? Sql.ToText(operand)
                    : new CaseExpression(operand, clauses, Sql.ToText(operand), typeof(string), stringMapping);
            }

            default:
                throw TranslationErrors.Untranslatable(
                    origin,
                    enumType.IsDefined(typeof(FlagsAttribute), inherit: false)
                        ? $"the [Flags] enum '{enumType.Name}' cannot be converted to its name in SQL."
                        : $"the enum '{enumType.Name}' has a value converter, so its name cannot be computed in SQL.",
                    "Compare enum values instead of their names, or convert to text after loading the rows.");
        }
    }

    /// <summary>
    /// C# compiles <c>o.Status == OrderStatus.Paid</c> as <c>(int)o.Status == 2</c>. Undo that so the comparison uses
    /// the enum property's mapping (and its converter, e.g. enum-to-string), when both sides are values of one enum. Other
    /// operands stay numbers: <c>(int)o.Level == 257</c> is false for every value of a <c>byte</c> enum.
    /// </summary>
    private static (Expression Left, Expression Right) UnwrapEnumConversions(Expression left, Expression right)
    {
        switch (UnwrapEnum(left), UnwrapEnum(right))
        {
            case ({ } leftEnum, { } rightEnum):
                return (Nullable.GetUnderlyingType(leftEnum.Type) ?? leftEnum.Type) == (Nullable.GetUnderlyingType(rightEnum.Type) ?? rightEnum.Type)
                    ? (leftEnum, rightEnum)
                    : (left, right);
            case ({ } leftEnum, null) when ToEnumConstant(right, leftEnum.Type) is { } constant:
                return (leftEnum, constant);
            case (null, { } rightEnum) when ToEnumConstant(left, rightEnum.Type) is { } constant:
                return (constant, rightEnum);
            default:
                return (left, right);
        }
    }

    /// <summary>The enum operand of a cast that keeps its value: to the underlying type or a wider number.</summary>
    private static Expression? UnwrapEnum(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert
           && (Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type) is { IsEnum: true } enumType
           && Enum.GetUnderlyingType(enumType) is var number
           && (Nullable.GetUnderlyingType(convert.Type) ?? convert.Type) is var target
           && (target == number || IsWidening(number, target))
            ? convert.Operand
            : null;

    /// <summary>A literal integer as a value of the enum, or null when it is no literal or the enum's type cannot hold it.</summary>
    private static ConstantExpression? ToEnumConstant(Expression literal, Type enumType)
    {
        if (!IsLiteral(literal))
        {
            return null;
        }

        var value = literal is ConstantExpression constant ? constant.Value : Evaluate(literal);
        return value is null
            ? Expression.Constant(null)
            : ToEnum(value, Nullable.GetUnderlyingType(enumType) ?? enumType) is { } enumValue ? Expression.Constant(enumValue, enumType) : null;
    }

    /// <summary>An integer (or enum) value as a value of the enum, or null when the enum's type cannot hold it.</summary>
    private static object? ToEnum(object value, Type enumType)
    {
        if (value.GetType() is var type && !type.IsEnum && !IsIntegral(type))
        {
            return null;
        }

        var enumValue = Enum.ToObject(enumType, value);
        return System.Convert.ToDecimal(enumValue, CultureInfo.InvariantCulture) == System.Convert.ToDecimal(value, CultureInfo.InvariantCulture) ? enumValue : null;
    }

    /// <summary>
    /// <c>a &amp; b</c>, <c>a | b</c>, <c>a ^ b</c> and <c>~a</c> of enum values, which C# computes on numbers and casts back
    /// to the enum: computed in the enum's store type, without casts. Null for other operands.
    /// </summary>
    private SqlExpression? TranslateEnumOperator(UnaryExpression convert, Type enumType)
    {
        switch (convert.Operand)
        {
            case BinaryExpression { NodeType: ExpressionType.And or ExpressionType.Or or ExpressionType.ExclusiveOr } binary
                when EnumOperand(binary.Left) is { } left && EnumOperand(binary.Right) is { } right:
            {
                var (leftSql, rightSql) = (TranslateSql(left), TranslateSql(right));
                RequireIntegerStores(leftSql, rightSql, binary);
                var operatorType = binary.NodeType switch
                {
                    ExpressionType.And => SqlBinaryOperator.BitwiseAnd,
                    ExpressionType.Or => SqlBinaryOperator.BitwiseOr,
                    _ => SqlBinaryOperator.ExclusiveOr,
                };
                // A literal of the store type: smallint & 1 would be an int, which the reader cannot read as the enum.
                var mapping = leftSql.TypeMapping ?? rightSql.TypeMapping ?? MappingFor(convert, enumType);
                return Sql.MakeBinary(
                    operatorType,
                    TypedLiteral(Sql.ApplyTypeMapping(leftSql, mapping)!),
                    TypedLiteral(Sql.ApplyTypeMapping(rightSql, mapping)!),
                    convert.Type);
            }

            case UnaryExpression { NodeType: ExpressionType.Not } not when EnumOperand(not.Operand) is { } operand:
                return BitwiseNot(not, operand, convert.Type);

            default:
                return null;
        }

        Expression? EnumOperand(Expression expression)
            => UnwrapEnum(expression) is { } operand
                ? (Nullable.GetUnderlyingType(operand.Type) ?? operand.Type) == enumType ? operand : null
                : ToEnumConstant(expression, enumType);
    }

    private static void RequireIntegerStores(SqlExpression left, SqlExpression right, Expression origin)
    {
        if (IsStoredAsNonInteger(left) || IsStoredAsNonInteger(right))
        {
            // M-12: e.g. (o.Flags & Flags.Gift) != 0 on flags stored as text would reach the database as text & text.
            throw TranslationErrors.Untranslatable(
                origin,
                "a bitwise operator cannot be applied to a value stored through a value converter in a non-integer column (e.g. an enum stored as text).",
                "Store the flags as a number (the default for enums), or compare whole values with == or Contains.");
        }
    }

    /// <summary>
    /// The number of an enum value, typed as the enum's underlying type: from there on it converts, computes and compares
    /// as a number property. An enum stored in another form has no number in SQL.
    /// </summary>
    private SqlExpression EnumNumber(SqlExpression operand, Type enumType, Expression origin)
    {
        operand = Sql.ApplyDefaultTypeMapping(operand);
        if (operand.TypeMapping?.Converter is not { StoresEnumNumber: true })
        {
            throw TranslationErrors.Untranslatable(
                origin,
                $"the enum '{enumType.Name}' is stored through a value converter (for example as text), so its number cannot be computed in SQL.",
                "Compare enum values instead of numbers (o.Status == Status.Paid), or store the enum as a number (the default).");
        }

        var number = Enum.GetUnderlyingType(enumType);
        return WithMapping(operand, number, MappingFor(origin, number));
    }

    /// <summary>A number of the enum's underlying type as the enum: the same stored value, read and compared as the enum.</summary>
    private SqlExpression EnumFromNumber(SqlExpression number, Type type, Type enumType, Expression origin)
    {
        number = Sql.ApplyDefaultTypeMapping(number);
        return WithMapping(
            number,
            type,
            number.TypeMapping is null || ReferenceEquals(number.TypeMapping, MappingFor(origin, Enum.GetUnderlyingType(enumType)))
                ? MappingFor(origin, enumType)
                : number.TypeMapping.WithConverter(Metadata.Conventions.RuntimeConverters.EnumToUnderlying(enumType)));
    }

    /// <summary>The same SQL value under another mapping of its store type, or a CAST when the store types differ.</summary>
    private SqlExpression WithMapping(SqlExpression sql, Type type, Storage.TypeMapping mapping)
        => sql.TypeMapping?.ProviderClrType != mapping.ProviderClrType
            ? Sql.Convert(sql, type, mapping)
            : sql switch
            {
                ColumnExpression column => new ColumnExpression(column.Name, column.TableAlias, type, mapping, column.IsNullable),
                SqlBinaryExpression binary => new SqlBinaryExpression(binary.OperatorType, binary.Left, binary.Right, type, mapping),
                SqlUnaryExpression unary => new SqlUnaryExpression(unary.OperatorType, unary.Operand, type, mapping),
                SqlFunctionExpression function => new SqlFunctionExpression(function.Name, function.Arguments, type, mapping, function.Schema, function.IsBuiltIn, function.IsNullable),
                SqlTemplateExpression template => new SqlTemplateExpression(template.Template, template.Arguments, type, mapping, template.IsNullable),
                CaseExpression @case => new CaseExpression(@case.Operand, @case.WhenClauses, @case.ElseResult, type, mapping),
                ScalarSubqueryExpression subquery => new ScalarSubqueryExpression(subquery.Subquery, type, mapping),
                _ => Sql.Convert(sql, type, mapping),
            };

    /// <summary>A captured enum value converted as C# converts it, when the query runs.</summary>
    private SqlExpression ConvertedEnumParameter(QueryParameterExpression parameter, Type type)
    {
        var from = Nullable.GetUnderlyingType(parameter.Type) ?? parameter.Type;
        var to = Nullable.GetUnderlyingType(type) ?? type;
        return DerivedParameter(parameter, to.Name, type, v =>
        {
            var number = System.Convert.ChangeType(v, Enum.GetUnderlyingType(from), CultureInfo.InvariantCulture);
            return to.IsEnum ? Enum.ToObject(to, number) : number.GetType() == to ? number : Evaluate(Expression.Convert(Expression.Constant(number), to));
        });
    }

    /// <summary>
    /// A captured number compared with an enum that is not stored as its number: sent as the enum's value, through the
    /// column's converter.
    /// </summary>
    private SqlExpression EnumParameter(QueryParameterExpression parameter, Type enumType)
        => DerivedParameter(
            parameter,
            enumType.Name,
            enumType,
            v => ToEnum(v, enumType) ?? throw new InvalidOperationException(
                $"EF Micro: a number compared with the enum '{enumType.Name}', which is stored through a value converter, is not in the range of the enum's type '{Enum.GetUnderlyingType(enumType).Name}'."));

    private SqlExpression TranslateUnary(UnaryExpression unary)
    {
        switch (unary.NodeType)
        {
            case ExpressionType.Not when unary.Type == typeof(bool):
                return Negate(AsCondition(TranslateSql(unary.Operand)));
            case ExpressionType.Not when unary.Type == typeof(bool?):
                // Typed bool?, so as a value it keeps its NULL (the condition of a value-converted boolean is a bool predicate).
                return new SqlUnaryExpression(SqlUnaryOperator.Not, Sql.ApplyDefaultTypeMapping(AsCondition(TranslateSql(unary.Operand))), typeof(bool?), Sql.BoolTypeMapping);
            case ExpressionType.Not:
                return BitwiseNot(unary, unary.Operand, unary.Type);
            case ExpressionType.Negate or ExpressionType.NegateChecked:
                return Sql.Negate(TranslateSql(unary.Operand));
            case ExpressionType.UnaryPlus or ExpressionType.Quote:
                return TranslateSql(unary.Operand);
            case ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs:
                return TranslateConvert(unary);
            case ExpressionType.ArrayLength when IsCountableCollection(unary.Operand):
                return ToScalarSql(CountRows(TranslateSequence(unary.Operand), isLong: false), unary);
            default:
                throw TranslationErrors.Untranslatable(unary, $"the operator '{unary.NodeType}' is not supported.");
        }
    }

    private SqlUnaryExpression BitwiseNot(UnaryExpression not, Expression operandExpression, Type type)
    {
        // ~x has the store type of x.
        if (IsStoredAsNonInteger(TranslateSql(UnwrapEnum(operandExpression) ?? operandExpression)))
        {
            // M-12: as for & | ^, ~ on flags stored as text (or a value converted to decimal) would reach the
            // database as ~text.
            throw TranslationErrors.Untranslatable(
                not,
                "the bitwise complement operator (~) cannot be applied to a value stored through a value converter in a non-integer column (e.g. an enum stored as text).",
                "Store the value as a number (the default for enums), or compare whole values with == or Contains.");
        }

        var operand = Sql.ApplyDefaultTypeMapping(TranslateSql(operandExpression));
        return new SqlUnaryExpression(SqlUnaryOperator.BitwiseNot, operand, type, operand.TypeMapping);
    }

    private SqlExpression TranslateConvert(UnaryExpression convert)
    {
        // (int?)null, (decimal)5: a literal of the target type, not a CAST.
        if (convert.Method is null && IsLiteral(convert))
        {
            return new SqlConstantExpression(Evaluate(convert), convert.Type, null);
        }

        var from = Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type;
        var to = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;

        // A captured char widened to a number (n.I == c) is sent as its code.
        if (convert.Operand is QueryParameterExpression parameter && from == typeof(char) && Metadata.Conventions.BuiltInConverterFactory.IsNumeric(to))
        {
            return DerivedParameter(parameter, "code", convert.Type, v => System.Convert.ChangeType((int)(char)v, to, CultureInfo.InvariantCulture));
        }

        if (convert.Operand is QueryParameterExpression enumParameter && from.IsEnum && from != to
            && (to.IsEnum || to == typeof(char) || Metadata.Conventions.BuiltInConverterFactory.IsNumeric(to)))
        {
            return ConvertedEnumParameter(enumParameter, convert.Type);
        }

        if (to.IsEnum && TranslateEnumOperator(convert, to) is { } enumOperator)
        {
            return enumOperator;
        }

        return ConvertTranslated(convert, TranslateSql(convert.Operand));
    }

    /// <summary>The conversion <paramref name="convert"/> applied to its translated operand.</summary>
    private SqlExpression ConvertTranslated(UnaryExpression convert, SqlExpression operand)
    {
        var from = Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type;
        var to = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;

        if (convert.Operand.Type == typeof(bool) && to == typeof(bool))
        {
            // (bool?)(x.A > 1): the C# comparison is never null, also where NULL would be seen.
            return AsValue(operand);
        }

        // Nullable lifting and boxing do not change the stored value.
        if (from == to || to == typeof(object) || to.IsAssignableFrom(from))
        {
            return operand;
        }

        if (!from.IsEnum && !to.IsEnum)
        {
            return ConvertNumber(convert, operand, from, convert.Type);
        }

        // An enum converts as its number, and a number to the enum as a number of the enum's underlying type.
        if (from.IsEnum)
        {
            operand = EnumNumber(operand, from, convert);
            from = Enum.GetUnderlyingType(from);
        }

        if (!to.IsEnum)
        {
            return from == to ? operand : ConvertNumber(convert, operand, from, convert.Type);
        }

        var number = Enum.GetUnderlyingType(to);
        return EnumFromNumber(from == number ? operand : ConvertNumber(convert, operand, from, number), convert.Type, to, convert);
    }

    /// <summary>A number (or char) converted to <paramref name="type"/>, another number type or char.</summary>
    private SqlExpression ConvertNumber(UnaryExpression convert, SqlExpression operand, Type from, Type type)
    {
        var to = Nullable.GetUnderlyingType(type) ?? type;

        // (char)n: the character with that code (Q-12), not the number's text.
        if (to == typeof(char) && IsIntegral(from)
            && (operand.TypeMapping?.Converter is null
                || operand.TypeMapping.Converter is Metadata.Conventions.RuntimeConverters.CastingConverter { ProviderClrType: var stored } && IsIntegral(stored)))
        {
            return Sql.CharFromCode(operand, type, MappingFor(convert, typeof(char)));
        }

        // (int)decimal and (int)double truncate in C# (Q-12); PostgreSQL's CAST rounds.
        if (IsIntegral(to) && (from == typeof(decimal) || from == typeof(double) || from == typeof(float)) && operand.TypeMapping?.Converter is null
            && !Sql.CastTruncatesFractions)
        {
            operand = Sql.Truncate(operand);
        }

        if (operand.TypeMapping?.Converter is { } converter)
        {
            // M-1: a built-in casting converter stores the same value in another type: a byte in a smallint is cast
            // like a number, a char in a one-character string converts to its code.
            if (converter is Metadata.Conventions.RuntimeConverters.CastingConverter && Metadata.Conventions.BuiltInConverterFactory.IsNumeric(to))
            {
                if (Metadata.Conventions.BuiltInConverterFactory.IsNumeric(converter.ProviderClrType))
                {
                    return Sql.Convert(operand, type, MappingFor(convert, to));
                }

                if (converter.ModelClrType == typeof(char))
                {
                    var code = Sql.CharCode(operand, to == typeof(int) ? type : typeof(int));
                    return to == typeof(int) ? code : Sql.Convert(code, type, MappingFor(convert, to));
                }
            }

            throw TranslationErrors.Untranslatable(convert, $"a value-converted property ('{from.Name}') cannot be cast to '{to.Name}' in SQL.");
        }

        return Sql.Convert(operand, type, MappingFor(convert, to));
    }

    private static bool IsIntegral(Type type)
        => type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
           || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong);

    private Storage.TypeMapping MappingFor(Expression origin, Type type)
        => _context.SqlFactory.TypeMappingSource.FindMapping(type)
           ?? throw TranslationErrors.Untranslatable(origin, $"there is no store type for '{type.Name}'.");

    /// <summary>
    /// The operands of a comparison. C# widens small operands to int (<c>n.B &gt; 3</c> is <c>(int)n.B &gt; 3</c>,
    /// <c>n.Grade == 'A'</c> is <c>(int)n.Grade == 65</c>); when the column stores its value through a built-in casting
    /// converter (byte in a smallint, char in a one-character string) the comparison is made in the store type instead
    /// (M-1): a numeric store is compared with the other side as a number; a char store with another char column, a
    /// char parameter or a constant in the char range. Otherwise the conversion is translated as usual. An enum stored as
    /// its number is a numeric store too: <c>(int)o.Level &lt; 300</c> compares the column, without a cast.
    /// </summary>
    private (SqlExpression Left, SqlExpression Right) TranslateComparisonOperands(Expression left, Expression right)
    {
        (left, right) = UnwrapEnumConversions(WithoutLift(left), WithoutLift(right));
        var leftWidened = TranslateWidened(left);
        var rightWidened = TranslateWidened(right);

        if (leftWidened is { } l && InStoreType(l, rightWidened, right) is { } rightSql)
        {
            return (l.Operand, rightSql);
        }

        if (rightWidened is { } r && InStoreType(r, leftWidened, left) is { } leftSql)
        {
            return (leftSql, r.Operand);
        }

        var leftSqlValue = leftWidened is { } a ? ConvertTranslated(a.Convert, a.Operand) : TranslateSql(left);
        var rightSqlValue = rightWidened is { } b ? ConvertTranslated(b.Convert, b.Operand) : TranslateSql(right);
        return (leftSqlValue, rightSqlValue);
    }

    /// <summary><c>(int)o.Status</c> of <c>(int?)(int)o.Status</c>, which the compiler writes to compare it with an <c>int?</c>.</summary>
    private static Expression WithoutLift(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null, Operand: UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } cast } lift
           && Nullable.GetUnderlyingType(lift.Type) == cast.Type
            ? cast
            : expression;

    private enum StoredAs
    {
        Other,
        Number,
        CharText,

        /// <summary>An enum stored through a converter in another form than its number.</summary>
        ConvertedEnum,
    }

    /// <summary>A widening numeric conversion of a translated (non-literal, non-parameter) operand; also of an enum.</summary>
    private (UnaryExpression Convert, SqlExpression Operand, StoredAs Store)? TranslateWidened(Expression expression)
    {
        if (expression is not UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert
            || IsLiteral(convert.Operand)
            || convert.Operand is QueryParameterExpression)
        {
            return null;
        }

        if (UnwrapEnum(convert) is { } enumOperand)
        {
            var value = Sql.ApplyDefaultTypeMapping(TranslateSql(enumOperand));
            return (convert, value, value.TypeMapping?.Converter is { StoresEnumNumber: true } ? StoredAs.Number : StoredAs.ConvertedEnum);
        }

        if (!IsWidening(Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type, Nullable.GetUnderlyingType(convert.Type) ?? convert.Type))
        {
            return null;
        }

        var operand = TranslateSql(convert.Operand);
        var store = operand.TypeMapping?.Converter is Metadata.Conventions.RuntimeConverters.CastingConverter converter
            ? Metadata.Conventions.BuiltInConverterFactory.IsNumeric(converter.ProviderClrType) ? StoredAs.Number
            : converter.ModelClrType == typeof(char) && converter.ProviderClrType == typeof(string) ? StoredAs.CharText
            : StoredAs.Other
            : StoredAs.Other;
        return (convert, operand, store);
    }

    /// <summary>The other side of a comparison with <paramref name="widened"/>'s store value, or null when it cannot be compared in the store type.</summary>
    private SqlExpression? InStoreType(
        (UnaryExpression Convert, SqlExpression Operand, StoredAs Store) widened,
        (UnaryExpression Convert, SqlExpression Operand, StoredAs Store)? otherWidened,
        Expression other)
    {
        switch (widened.Store)
        {
            case StoredAs.Number:
                // Numbers compare by value whatever their SQL types; the other side keeps its own type.
                return otherWidened is { } o
                    ? o.Store == StoredAs.Number ? o.Operand : ConvertTranslated(o.Convert, o.Operand)
                    : Sql.ApplyDefaultTypeMapping(TranslateSql(other));
            case StoredAs.CharText when otherWidened is { Store: StoredAs.CharText } otherChar:
                return otherChar.Operand;
            case StoredAs.CharText when other is UnaryExpression { NodeType: ExpressionType.Convert, Operand: QueryParameterExpression { } parameter }
                                        && (Nullable.GetUnderlyingType(parameter.Type) ?? parameter.Type) == typeof(char):
                return TranslateSql(parameter);
            case StoredAs.CharText when otherWidened is null && IsLiteral(other) && Evaluate(other) is { } value
                                        && System.Convert.ToInt64(value, CultureInfo.InvariantCulture) is >= char.MinValue and <= char.MaxValue and var code:
                return new SqlConstantExpression((char)code, typeof(char), null);
            case StoredAs.ConvertedEnum when (other is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } cast ? cast.Operand : other) is QueryParameterExpression number
                                             && (Nullable.GetUnderlyingType(number.Type) ?? number.Type) is var numberType && (numberType.IsEnum || IsIntegral(numberType)):
                return EnumParameter(number, Nullable.GetUnderlyingType(widened.Convert.Operand.Type) ?? widened.Convert.Operand.Type);
            default:
                return null;
        }
    }

    /// <summary>C#'s implicit numeric conversions (the ones it inserts to compare or compute with small types).</summary>
    private static bool IsWidening(Type from, Type to)
    {
        if (from == to)
        {
            return false;
        }

        return Type.GetTypeCode(from) switch
        {
            TypeCode.SByte => to == typeof(short) || to == typeof(int) || to == typeof(long) || IsFloating(to),
            TypeCode.Byte or TypeCode.Char => (to == typeof(short) && from == typeof(byte)) || to == typeof(ushort) || to == typeof(int) || to == typeof(uint)
                                             || to == typeof(long) || to == typeof(ulong) || IsFloating(to),
            TypeCode.Int16 => to == typeof(int) || to == typeof(long) || IsFloating(to),
            TypeCode.UInt16 => to == typeof(int) || to == typeof(uint) || to == typeof(long) || to == typeof(ulong) || IsFloating(to),
            TypeCode.Int32 => to == typeof(long) || IsFloating(to),
            TypeCode.UInt32 => to == typeof(long) || to == typeof(ulong) || IsFloating(to),
            TypeCode.Int64 or TypeCode.UInt64 => IsFloating(to),
            TypeCode.Single => to == typeof(double),
            _ => false,
        };

        static bool IsFloating(Type type) => type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

    private SqlExpression TranslateConditional(ConditionalExpression conditional)
    {
        var test = AsCondition(TranslateSql(conditional.Test));
        if (test is SqlConstantExpression { Value: bool constant })
        {
            return TranslateSql(constant ? conditional.IfTrue : conditional.IfFalse);
        }

        var ifTrue = AsValue(TranslateSql(conditional.IfTrue));
        var ifFalse = InSameConversion(ifTrue, AsValue(TranslateSql(conditional.IfFalse)), conditional);
        var mapping = ifTrue.TypeMapping ?? ifFalse.TypeMapping;
        return Sql.Case([new CaseWhenClause(test, TypedLiteral(Sql.ApplyTypeMapping(ifTrue, mapping)!))], TypedLiteral(Sql.ApplyTypeMapping(ifFalse, mapping)!));
    }

    // ------------------------------------------------------------------ equality and null semantics (QRY-7)

    /// <summary>
    /// Translates <c>left == right</c> with C# semantics. Entities compare by key, complex values member by member
    /// (VAL-1), anonymous types member by member; <c>null</c> comparisons become IS NULL.
    /// </summary>
    private SqlExpression TranslateEquality(Expression left, Expression right, Expression origin)
    {
        if ((IsNullConstant(right) && TryTranslateMissing(left, out var missing)) || (IsNullConstant(left) && TryTranslateMissing(right, out missing)))
        {
            return missing;
        }

        var leftResolved = ResolveOperand(left);
        var rightResolved = ResolveOperand(right);
        if (leftResolved is CollectionNavigationBinding || rightResolved is CollectionNavigationBinding)
        {
            return CollectionEquality(leftResolved, rightResolved, origin);
        }

        if ((IsNullConstant(rightResolved) ? leftResolved : IsNullConstant(leftResolved) ? rightResolved : null) is ConditionalExpression conditional && !IsScalarType(conditional.Type))
        {
            return ConditionalIsNull(conditional, origin);
        }

        if (IsStructural(leftResolved) || IsStructural(rightResolved))
        {
            return StructuralEquality(leftResolved, rightResolved, origin);
        }

        var (leftSql, rightSql) = TranslateComparisonOperands(left, right);
        return Equal(leftSql, rightSql, origin);
    }

    /// <summary>
    /// <c>query.Select(o => new { … }).FirstOrDefault() == null</c>: a constructed element is never null, so the value is
    /// null when there is no element.
    /// </summary>
    private bool TryTranslateMissing(Expression expression, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SqlExpression? missing)
    {
        missing = null;
        if (StripConvert(expression) is not MethodCallExpression call || !IsSequenceOperator(call.Method) || !IsSingleResultOperator(call.Method.Name)
            || IsScalarType(call.Type) || _context.Model.FindEntityType(call.Type) is not null)
        {
            return false;
        }

        ShapedQuery query;
        if (call.Method.Name is nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault))
        {
            query = TranslateSequence(call);
        }
        else
        {
            query = TranslateSequence(call.Arguments[0]);
            if (call.Arguments.Count == 2 && IsLambda(call, 1, 1))
            {
                query = TranslateWhere(query, GetLambda(call, 1));
            }
            else if (call.Arguments.Count != 1)
            {
                return false;
            }
        }

        if (query.Projection is not (NewExpression or MemberInitExpression))
        {
            return false;
        }

        missing = Sql.Not(Sql.Exists(AsExistsSubquery(query)));
        return true;
    }

    /// <summary><c>(test ? a : b) == null</c> for entities and other values that are not scalars: whether the branch the test selects is null.</summary>
    private SqlExpression ConditionalIsNull(ConditionalExpression conditional, Expression origin)
    {
        var test = AsCondition(TranslateSql(conditional.Test));
        var ifTrue = BranchIsNull(conditional.IfTrue);
        var ifFalse = BranchIsNull(conditional.IfFalse);
        return (ifTrue, ifFalse) switch
        {
            (_, SqlConstantExpression { Value: true }) => Simplify(Sql.OrElse(Negate(test), ifTrue)),
            (SqlConstantExpression { Value: true }, _) => Simplify(Sql.OrElse(test, ifFalse)),
            _ => Simplify(Sql.OrElse(Simplify(Sql.AndAlso(test, ifTrue)), Simplify(Sql.AndAlso(Negate(test), ifFalse)))),
        };

        // A constructed object is never null.
        SqlExpression BranchIsNull(Expression branch)
            => StripConvert(branch) is NewExpression or MemberInitExpression
                ? Sql.Constant(false, typeof(bool), Sql.BoolTypeMapping)
                : TranslateEquality(branch, Expression.Constant(null, conditional.Type), origin);
    }

    /// <summary>
    /// Collection navigations compare as in EF Core: equal when they are the same navigation of the same entity, null
    /// when that entity is missing.
    /// </summary>
    private SqlExpression CollectionEquality(Expression left, Expression right, Expression origin)
    {
        if (IsNullConstant(left) || IsNullConstant(right))
        {
            var collection = (CollectionNavigationBinding)(IsNullConstant(left) ? right : left);
            return StructuralEquality(collection.Parent, Expression.Constant(null, collection.Parent.Type), origin);
        }

        if (left is CollectionNavigationBinding a && right is CollectionNavigationBinding b)
        {
            return ReferenceEquals(a.Navigation, b.Navigation)
                ? StructuralEquality(a.Parent, b.Parent, origin)
                : Sql.Constant(false, typeof(bool), Sql.BoolTypeMapping);
        }

        throw TranslationErrors.Untranslatable(origin, "a collection navigation can only be compared with null or another collection navigation.");
    }

    /// <summary>
    /// <c>a.Equals((object)b)</c> of values of different types is false in C#, even for equal numbers (two nulls are
    /// equal). Returns <see langword="null"/> when the types are the same or not known.
    /// </summary>
    private SqlExpression? MismatchedEquals(Expression left, Expression right)
    {
        var (a, b) = (UnwrapObjectConversion(left), UnwrapObjectConversion(right));
        var (aType, bType) = (ValueType(a), ValueType(b));
        if (aType is null || bType is null || aType == bType || !IsScalarType(aType) || !IsScalarType(bType))
        {
            return null;
        }

        return IsNullableType(a.Type) && IsNullableType(b.Type)
            ? Sql.AndAlso(Sql.IsNull(TranslateSql(a)), Sql.IsNull(TranslateSql(b)))
            : Sql.Constant(false, typeof(bool), Sql.BoolTypeMapping);

        static Type? ValueType(Expression expression)
        {
            var type = expression is ConstantExpression { Value: var value } ? value?.GetType() : expression.Type;
            type = type is null ? null : Nullable.GetUnderlyingType(type) ?? type;
            return type == typeof(object) ? null : type;
        }
    }

    private Expression ResolveOperand(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert
               && !convert.Type.IsValueType && !convert.Operand.Type.IsValueType)
        {
            expression = convert.Operand;
        }

        return Resolve(expression);
    }

    private static bool IsStructural(Expression expression)
        => expression is EntityBinding or ComplexBinding or NewExpression { Members: not null } or MemberInitExpression || IsOptionalElement(expression, out _);

    /// <summary>Whether <paramref name="expression"/> is an element of an optional join (<see cref="NullWhenMissing"/>).</summary>
    private static bool IsOptionalElement(Expression expression, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SqlExpression? exists)
    {
        exists = expression is ConditionalExpression { Test: ScalarBinding test, IfTrue: NewExpression or MemberInitExpression, IfFalse: ConstantExpression { Value: null } }
            ? test.Sql
            : null;
        return exists is not null;
    }

    private SqlExpression StructuralEquality(Expression left, Expression right, Expression origin)
    {
        if (IsNullConstant(right))
        {
            (left, right) = (right, left);
        }

        if (IsNullConstant(left))
        {
            if (IsOptionalElement(right, out var exists))
            {
                return Negate(exists);
            }

            return right switch
            {
                EntityBinding entity => AndAll(KeyOrAllColumns(entity).Select(c => (SqlExpression)Sql.IsNull(c))),
                ComplexBinding complex => AndAll(AllProperties(complex.ComplexType).Select(p => (SqlExpression)Sql.IsNull(complex.Columns[p]))),
                _ => throw TranslationErrors.Untranslatable(origin, "this value cannot be compared with null."),
            };
        }

        var pairs = new List<(SqlExpression, SqlExpression)>();
        switch (left, right)
        {
            case (EntityBinding a, EntityBinding b) when a.EntityType == b.EntityType && a.EntityType.PrimaryKey is { } key:
                pairs.AddRange(key.Properties.Select(p => (a.Columns[p], b.Columns[p])));
                break;
            case (EntityBinding { IsNullable: false } a, EntityBinding { IsNullable: false } b) when a.EntityType != b.EntityType:
                return Sql.Constant(false, typeof(bool), Sql.BoolTypeMapping);
            case (EntityBinding a, QueryParameterExpression p) when a.EntityType.PrimaryKey is { } key:
                pairs.AddRange(key.Properties.Select(k => (a.Columns[k], (SqlExpression)DerivedParameter(p, k.Name, k.ClrType, v => k.Accessor.GetValue(v)))));
                break;
            case (QueryParameterExpression, EntityBinding):
            case (QueryParameterExpression, ComplexBinding):
                return StructuralEquality(right, left, origin);
            case (ComplexBinding a, ComplexBinding b) when a.ComplexType.ClrType == b.ComplexType.ClrType:
                var bProperties = AllProperties(b.ComplexType).ToList();
                var aProperties = AllProperties(a.ComplexType).ToList();
                for (var i = 0; i < aProperties.Count; i++)
                {
                    pairs.Add((a.Columns[aProperties[i]], b.Columns[bProperties[i]]));
                }

                break;
            case (ComplexBinding a, QueryParameterExpression p):
                foreach (var property in AllProperties(a.ComplexType))
                {
                    var getter = ComplexMemberGetter(a.ComplexProperty, property);
                    pairs.Add((a.Columns[property], DerivedParameter(p, string.Join("_", ComplexPathNames(a.ComplexProperty, property)), property.ClrType, getter)));
                }

                break;
            case (NewExpression or MemberInitExpression, NewExpression or MemberInitExpression):
            {
                var leftProjection = TranslateProjection(left);
                ThrowIfUnknownObject(leftProjection, origin);
                var leftParts = Flatten(leftProjection, origin, forDistinct: true);
                var rightParts = Flatten(AlignMembers(leftProjection, TranslateProjection(right), origin), origin, forDistinct: true);
                if (leftParts.Count != rightParts.Count)
                {
                    throw TranslationErrors.Untranslatable(origin, "the compared values do not have the same shape.");
                }

                pairs.AddRange(leftParts.Select((p, i) => (p.Sql, rightParts[i].Sql)));
                break;
            }

            default:
                throw TranslationErrors.Untranslatable(
                    origin,
                    "these values cannot be compared in SQL.",
                    "Compare keys or properties instead, e.g. o.Customer.Id == customerId.");
        }

        return AndAll(pairs.Select(p => Equal(p.Item1, p.Item2, origin)));
    }

    private static IEnumerable<SqlExpression> KeyOrAllColumns(EntityBinding entity)
        => entity.EntityType.PrimaryKey is { } key ? key.Properties.Select(p => entity.Columns[p]) : entity.Columns.Values;

    private static IEnumerable<string> ComplexPathNames(IComplexProperty root, IProperty property)
    {
        var started = false;
        foreach (var complex in property.ComplexPath)
        {
            if (started)
            {
                yield return complex.Name;
            }

            started |= ReferenceEquals(complex, root);
        }

        yield return property.Name;
    }

    /// <summary>Reads <paramref name="property"/> from an instance of <paramref name="root"/>'s complex type.</summary>
    private static Func<object, object?> ComplexMemberGetter(IComplexProperty root, IProperty property)
    {
        var path = new List<IComplexProperty>();
        var started = false;
        foreach (var complex in property.ComplexPath)
        {
            if (started)
            {
                path.Add(complex);
            }

            started |= ReferenceEquals(complex, root);
        }

        return value =>
        {
            object? current = value;
            foreach (var complex in path)
            {
                current = current is null ? null : complex.Accessor.GetValue(current);
            }

            return current is null ? null : property.Accessor.GetValue(current);
        };
    }

    /// <summary>A runtime parameter computed per execution from a member of another parameter's value.</summary>
    private SqlParameterExpression DerivedParameter(QueryParameterExpression source, string suffix, Type type, Func<object, object?> getter)
    {
        var name = source.Name + "_" + suffix;
        var sourceName = source.Name;
        return _context.AddRuntimeParameter(
            name,
            type,
            (_, values) => values.GetValueOrDefault(sourceName) is { } value ? getter(value) : null);
    }

    private SqlExpression AndAll(IEnumerable<SqlExpression> predicates)
    {
        SqlExpression? result = null;
        foreach (var predicate in predicates)
        {
            result = Sql.AndAlsoOptional(result, predicate);
        }

        return result ?? new SqlConstantExpression(true, typeof(bool), Sql.BoolTypeMapping);
    }

    private static bool IsNullConstant(Expression expression)
        => expression is ConstantExpression { Value: null } || (expression is UnaryExpression { NodeType: ExpressionType.Convert } convert && IsNullConstant(convert.Operand));

    /// <summary>
    /// Throws a translation error for two values stored through different conversions: the database compares and combines
    /// what is stored, where 250 hundredths are not 250.
    /// </summary>
    private void CheckSameConversion(SqlExpression left, SqlExpression right, Expression origin)
    {
        if (left.TypeMapping is { } a && right.TypeMapping is { } b && !IsNullConstant(left) && !IsNullConstant(right)
            && !StoredValueComparer.AreComparable(a, b, _context.Model))
        {
            throw TranslationErrors.Untranslatable(
                origin,
                $"the two values are stored through different value conversions ({a.StoreType} and {b.StoreType}), so the database cannot compare or combine them.",
                "Configure the same conversion for both properties, or load the values and combine them on the client.");
        }
    }

    /// <summary>
    /// <paramref name="right"/> to combine with <paramref name="left"/> into one value (a set operation, <c>??</c>, <c>?:</c>),
    /// which is read as the left side stores it: an enum stored as <c>bigint</c> is cast when the left one is an <c>int</c>.
    /// </summary>
    private SqlExpression InSameConversion(SqlExpression left, SqlExpression right, Expression origin)
    {
        CheckSameConversion(left, right, origin);
        return left.TypeMapping is { } stored && right.TypeMapping is { } other && stored.ProviderClrType != other.ProviderClrType
               && (Nullable.GetUnderlyingType(left.Type) ?? left.Type).IsEnum && !IsNullConstant(right)
            ? Sql.Convert(right, right.Type, stored)
            : right;
    }

    /// <summary>Scalar equality with C# null semantics; with an <paramref name="origin"/>, also checks the conversions.</summary>
    internal SqlExpression Equal(SqlExpression left, SqlExpression right, Expression? origin = null)
    {
        if (IsNullConstant(right))
        {
            return IsNullConstant(left) ? Sql.Constant(true, typeof(bool), Sql.BoolTypeMapping) : Sql.IsNull(left);
        }

        if (IsNullConstant(left))
        {
            return Sql.IsNull(right);
        }

        // C#: NaN equals nothing, itself included (PostgreSQL would say NaN = NaN).
        if (left is SqlConstantExpression { Value: double.NaN or float.NaN } || right is SqlConstantExpression { Value: double.NaN or float.NaN })
        {
            return Sql.Constant(false, typeof(bool), Sql.BoolTypeMapping);
        }

        // b == true / b == false on a non-nullable boolean.
        if (right is SqlConstantExpression { Value: bool rightBool } && left.Type == typeof(bool) && !SqlNullability.IsNullable(left) && left.TypeMapping?.Converter is null)
        {
            return rightBool ? AsCondition(left) : Negate(AsCondition(left));
        }

        if (left is SqlConstantExpression { Value: bool leftBool } && right.Type == typeof(bool) && !SqlNullability.IsNullable(right) && right.TypeMapping?.Converter is null)
        {
            return leftBool ? AsCondition(right) : Negate(AsCondition(right));
        }

        (left, right) = BooleanOperands(left, right);
        if (origin is not null)
        {
            CheckSameConversion(left, right, origin);
        }

        var equal = Sql.Equal(left, right);
        if (!SqlNullability.IsNullable(left) || !SqlNullability.IsNullable(right))
        {
            return equal;
        }

        // C#: null == null is true. SQL: NULL = NULL is unknown.
        return Sql.OrElse(equal, Sql.AndAlso(Sql.IsNull(equal.Left), Sql.IsNull(equal.Right)));
    }

    private static bool IsNullConstant(SqlExpression expression) => expression is SqlConstantExpression { Value: null };

    /// <summary>
    /// Negates a condition with C# semantics: the result is true exactly when the condition is not true. Comparisons with
    /// nullable operands add <c>OR x IS NULL</c>, AND/OR follow De Morgan, IS NULL flips (QRY-7).
    /// </summary>
    internal SqlExpression Negate(SqlExpression sql)
    {
        switch (sql)
        {
            case SqlConstantExpression { Value: bool value }:
                return new SqlConstantExpression(!value, typeof(bool), sql.TypeMapping ?? Sql.BoolTypeMapping);

            case SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not } not when not.Type == typeof(bool):
                return not.Operand.Type == typeof(bool?) && SqlNullability.IsNullable(not.Operand)
                    ? Sql.OrElse(not.Operand, Sql.IsNull(not.Operand))
                    : not.Operand;

            case SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull } isNull:
                return Sql.IsNotNull(isNull.Operand);

            case SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNotNull } isNotNull:
                return Sql.IsNull(isNotNull.Operand);

            case SqlBinaryExpression { OperatorType: SqlBinaryOperator.AndAlso } and:
                return Sql.OrElse(Negate(and.Left), Negate(and.Right));

            case SqlBinaryExpression { OperatorType: SqlBinaryOperator.OrElse } guardedOr when NegateGuardedComparison(guardedOr) is { } inverse:
                return inverse;

            case SqlBinaryExpression { OperatorType: SqlBinaryOperator.OrElse } or:
                return Sql.AndAlso(Negate(or.Left), Negate(or.Right));

            case SqlBinaryExpression { OperatorType: SqlBinaryOperator.Equal or SqlBinaryOperator.NotEqual or SqlBinaryOperator.LessThan
                or SqlBinaryOperator.LessThanOrEqual or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual } comparison:
            {
                var inverse = comparison.OperatorType switch
                {
                    SqlBinaryOperator.Equal => SqlBinaryOperator.NotEqual,
                    SqlBinaryOperator.NotEqual => SqlBinaryOperator.Equal,
                    SqlBinaryOperator.LessThan => SqlBinaryOperator.GreaterThanOrEqual,
                    SqlBinaryOperator.LessThanOrEqual => SqlBinaryOperator.GreaterThan,
                    SqlBinaryOperator.GreaterThan => SqlBinaryOperator.LessThanOrEqual,
                    _ => SqlBinaryOperator.LessThan,
                };
                SqlExpression result = new SqlBinaryExpression(inverse, comparison.Left, comparison.Right, typeof(bool), comparison.TypeMapping);
                if (SqlNullability.IsNullable(comparison.Left))
                {
                    result = Sql.OrElse(result, Sql.IsNull(comparison.Left));
                }

                if (SqlNullability.IsNullable(comparison.Right))
                {
                    result = Sql.OrElse(result, Sql.IsNull(comparison.Right));
                }

                return result;
            }

            case LikeExpression like:
            {
                SqlExpression result = Sql.Not(like);
                if (SqlNullability.IsNullable(like.Match))
                {
                    result = Sql.OrElse(result, Sql.IsNull(like.Match));
                }

                if (SqlNullability.IsNullable(like.Pattern))
                {
                    result = Sql.OrElse(result, Sql.IsNull(like.Pattern));
                }

                return result;
            }

            case InExpression { ValuesParameter: not null } inParameter:
                return inParameter.Negate();

            case InExpression @in:
            {
                SqlExpression result = Sql.Not(@in);
                if (SqlNullability.IsNullable(@in.Item))
                {
                    result = Sql.OrElse(result, Sql.IsNull(@in.Item));
                }

                return result;
            }

            case ExistsExpression exists:
                return Sql.Not(exists);

            case ColumnExpression or SqlParameterExpression or SqlFunctionExpression or ScalarSubqueryExpression or CaseExpression or SqlTemplateExpression
                when sql.Type == typeof(bool) || sql.Type == typeof(bool?):
            {
                var condition = AsCondition(sql);
                if (!ReferenceEquals(condition, sql))
                {
                    return Negate(condition);
                }

                // A boolean value, not a comparison: NOT NULL is NULL, as C#'s lifted ! on bool? (and x.Value of a null
                // throws in C#), so no "OR x IS NULL" is added.
                return Sql.Not(sql);
            }

            default:
                return Sql.Not(sql);
        }
    }

    /// <summary>
    /// <c>NOT (x &lt;&gt; y OR x IS NULL)</c> (the C# form of a comparison with nullable operands) is the plain inverse
    /// comparison <c>x = y</c> when every nullable operand is guarded: the comparison is then only true for non-null values.
    /// </summary>
    private SqlBinaryExpression? NegateGuardedComparison(SqlBinaryExpression or)
    {
        var guarded = new List<SqlExpression>();
        SqlExpression current = or;
        while (current is SqlBinaryExpression { OperatorType: SqlBinaryOperator.OrElse } next && next.Right is SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull } isNull)
        {
            guarded.Add(isNull.Operand);
            current = next.Left;
        }

        if (current is not SqlBinaryExpression { OperatorType: SqlBinaryOperator.Equal or SqlBinaryOperator.NotEqual or SqlBinaryOperator.LessThan
                or SqlBinaryOperator.LessThanOrEqual or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual } comparison
            || !guarded.All(g => SameOperand(g, comparison.Left) || SameOperand(g, comparison.Right))
            || (SqlNullability.IsNullable(comparison.Left) && !guarded.Exists(g => SameOperand(g, comparison.Left)))
            || (SqlNullability.IsNullable(comparison.Right) && !guarded.Exists(g => SameOperand(g, comparison.Right))))
        {
            return null;
        }

        var inverse = comparison.OperatorType switch
        {
            SqlBinaryOperator.Equal => SqlBinaryOperator.NotEqual,
            SqlBinaryOperator.NotEqual => SqlBinaryOperator.Equal,
            SqlBinaryOperator.LessThan => SqlBinaryOperator.GreaterThanOrEqual,
            SqlBinaryOperator.LessThanOrEqual => SqlBinaryOperator.GreaterThan,
            SqlBinaryOperator.GreaterThan => SqlBinaryOperator.LessThanOrEqual,
            _ => SqlBinaryOperator.LessThan,
        };
        return new SqlBinaryExpression(inverse, comparison.Left, comparison.Right, typeof(bool), comparison.TypeMapping);
    }

    private static bool SameOperand(SqlExpression guarded, SqlExpression operand)
    {
        while (operand is SqlUnaryExpression { OperatorType: SqlUnaryOperator.Convert } convert)
        {
            operand = convert.Operand;
        }

        return ReferenceEquals(guarded, operand)
               || (guarded is ColumnExpression a && operand is ColumnExpression b && a.Name == b.Name && a.TableAlias == b.TableAlias);
    }

    /// <summary>Removes constant TRUE/FALSE operands of AND/OR.</summary>
    private SqlExpression Simplify(SqlBinaryExpression binary)
    {
        var (left, right) = (binary.Left, binary.Right);
        if (binary.OperatorType == SqlBinaryOperator.AndAlso)
        {
            if (left is SqlConstantExpression { Value: true })
            {
                return right;
            }

            if (right is SqlConstantExpression { Value: true })
            {
                return left;
            }

            if (left is SqlConstantExpression { Value: false } || right is SqlConstantExpression { Value: false })
            {
                return new SqlConstantExpression(false, typeof(bool), Sql.BoolTypeMapping);
            }
        }
        else if (binary.OperatorType == SqlBinaryOperator.OrElse)
        {
            if (left is SqlConstantExpression { Value: false })
            {
                return right;
            }

            if (right is SqlConstantExpression { Value: false })
            {
                return left;
            }

            if (left is SqlConstantExpression { Value: true } || right is SqlConstantExpression { Value: true })
            {
                return new SqlConstantExpression(true, typeof(bool), Sql.BoolTypeMapping);
            }
        }

        return binary;
    }

    private static bool IsNullableType(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

    // ------------------------------------------------------------------ method calls

    private SqlExpression TranslateMethodCall(MethodCallExpression call)
    {
        var method = call.Method;

        if (IsSequenceOperator(method))
        {
            return TranslateSequenceMethod(call);
        }

        // MemoryExtensions.Contains(ReadOnlySpan<T>/Span<T>, T[, comparer]) — C# 14 array.Contains(x).
        if (method.DeclaringType == typeof(MemoryExtensions) && method.Name == nameof(MemoryExtensions.Contains)
            && (call.Arguments.Count == 2 || (call.Arguments.Count == 3 && call.Arguments[2] is ConstantExpression { Value: null })))
        {
            return TranslateContains(UnwrapSpan(call.Arguments[0]), call.Arguments[1], call);
        }

        if (method.DeclaringType == typeof(MemoryExtensions))
        {
            throw TranslationErrors.Untranslatable(
                call,
                $"the span method 'MemoryExtensions.{method.Name}' has no SQL translation.",
                "Only Contains on a local collection is supported; compute the rest before the query.");
        }

        // Instance Contains on local collections (List<T>, HashSet<T>, ...) or collection navigations.
        if (!method.IsStatic && method.Name == nameof(List<int>.Contains) && call.Arguments.Count == 1 && call.Object is not null
            && call.Object.Type != typeof(string) && IsSequenceType(call.Object.Type))
        {
            return TranslateContains(call.Object, call.Arguments[0], call);
        }

        if (method.DeclaringType == typeof(Enum) && method.Name == nameof(Enum.HasFlag) && call.Object is not null)
        {
            return TranslateHasFlag(call);
        }

        if (method.DeclaringType == typeof(MicroFunctions) && method.Name == nameof(MicroFunctions.Like))
        {
            var match = TranslateSql(call.Arguments[0]);
            return Sql.Like(match, TranslateSql(call.Arguments[1]), call.Arguments.Count > 2 ? TranslateSql(call.Arguments[2]) : null);
        }

        if (method.DeclaringType == typeof(string) && method.GetParameters().Any(p => p.ParameterType == typeof(StringComparison)))
        {
            throw TranslationErrors.Untranslatable(
                call,
                "string methods with a StringComparison argument cannot be translated: the database compares text with the column's collation.",
                "Remove the StringComparison argument (case sensitivity then follows the collation), or compare ToUpper()/ToLower() values.");
        }

        if (method.DeclaringType == typeof(string) && !method.IsStatic && call.Object is not null && call.Arguments.Count == 1
            && (call.Arguments[0].Type == typeof(string) || call.Arguments[0].Type == typeof(char))
            && method.Name is nameof(string.Contains) or nameof(string.StartsWith) or nameof(string.EndsWith))
        {
            return TranslateStringMatch(method.Name, TranslateSql(call.Object), call.Arguments[0]);
        }

        // string.Compare(a, b) and a.CompareTo(b): -1, 0 or 1 by the database collation.
        if (method.DeclaringType == typeof(string) && method.ReturnType == typeof(int)
            && ((method.Name == nameof(string.Compare) && method.IsStatic && call.Arguments.Count == 2)
                || (method.Name == nameof(string.CompareTo) && !method.IsStatic && call.Arguments.Count == 1 && call.Arguments[0].Type == typeof(string))))
        {
            var (a, b) = method.IsStatic ? (call.Arguments[0], call.Arguments[1]) : (call.Object!, call.Arguments[0]);
            return CompareStrings(TranslateSql(a), TranslateSql(b));
        }

        // s[i]: the one-character substring at i.
        if (method.DeclaringType == typeof(string) && method.Name == "get_Chars" && call.Object is not null && call.Arguments.Count == 1)
        {
            var text = TranslateSql(call.Object);
            var index = TranslateSql(call.Arguments[0]);
            if (text.TypeMapping?.Converter is null && index.TypeMapping?.Converter is null)
            {
                foreach (var translator in _context.Provider.MethodTranslators)
                {
                    if (translator.Translate(text, SubstringMethod, [index, Sql.Constant(1, typeof(int))], Sql) is { } substring)
                    {
                        return Sql.Convert(substring, call.Type, MappingFor(call, typeof(char)));
                    }
                }
            }
        }

        if (method.Name == nameof(object.Equals) && method.ReturnType == typeof(bool))
        {
            if (method.GetParameters()[^1].ParameterType == typeof(object)
                && (call.Object is null ? call.Arguments.Count == 2 : call.Arguments.Count == 1)
                && MismatchedEquals(call.Object ?? call.Arguments[0], call.Arguments[^1]) is { } mismatched)
            {
                return mismatched;
            }

            if (call.Object is not null && call.Arguments.Count == 1)
            {
                return TranslateEquality(call.Object, call.Arguments[0], call);
            }

            if (call.Object is null && call.Arguments.Count == 2)
            {
                return TranslateEquality(call.Arguments[0], call.Arguments[1], call);
            }
        }

        if (method.Name == nameof(Nullable<int>.GetValueOrDefault) && call.Object is not null && Nullable.GetUnderlyingType(call.Object.Type) is not null)
        {
            var value = Sql.ApplyDefaultTypeMapping(TranslateSql(call.Object));
            var fallback = call.Arguments.Count == 1
                ? TranslateSql(call.Arguments[0])
                : DefaultLiteral(value, call);
            return Sql.Function("COALESCE", [value, TypedLiteral(Sql.ApplyTypeMapping(fallback, value.TypeMapping)!)], call.Type, value.TypeMapping, isNullable: false);
        }

        // text.ToString() is the text.
        if (method.Name == nameof(ToString) && call.Arguments.Count == 0 && call.Object is { } receiver && UnwrapObjectConversion(receiver) is var ownText && ownText.Type == typeof(string))
        {
            return TranslateSql(ownText);
        }

        // enum.ToString(), bool.ToString(), char.ToString() as C# writes them (Q-12); Nullable<T>.ToString() of null is "".
        // Convert.ToString(x) gives the same.
        var textOf = method.Name != nameof(ToString) ? null
            : call.Arguments.Count == 0 ? call.Object
            : call.Arguments.Count == 1 && method.DeclaringType == typeof(Convert) ? call.Arguments[0]
            : null;
        textOf = textOf is null ? null : UnwrapObjectConversion(textOf);
        if (textOf is { } target
            && (Nullable.GetUnderlyingType(target.Type) ?? target.Type) is var targetType
            && (targetType.IsEnum || targetType == typeof(bool) || targetType == typeof(char)))
        {
            var text = ToDisplayText(TranslateSql(target), call);
            return Nullable.GetUnderlyingType(target.Type) is null ? text : EmptyWhenNull(text);
        }

        // Trim/TrimStart/TrimEnd(params char[]) with characters written in the query (Q-14): the characters as one string,
        // translated like Trim(char); no characters (an empty or null array) trim white space, as Trim() does.
        if (method.DeclaringType == typeof(string) && !method.IsStatic && call.Object is not null
            && method.Name is nameof(string.Trim) or nameof(string.TrimStart) or nameof(string.TrimEnd)
            && call.Arguments.Count == 1 && call.Arguments[0].Type == typeof(char[])
            && LiteralChars(call.Arguments[0]) is { } trimChars)
        {
            return TranslateTrimChars(call, TranslateSql(call.Object), trimChars);
        }

        var instance = call.Object is null ? null : TranslateSql(call.Object);
        var arguments = new SqlExpression[call.Arguments.Count];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = AsValue(TranslateSql(call.Arguments[i]));
        }

        // char overloads of string methods (IndexOf('a'), Replace('a', 'b'), Trim('a')): the char as a one-character string.
        if (method.DeclaringType == typeof(string) && !method.IsStatic)
        {
            var parameters = method.GetParameters();
            for (var i = 0; i < arguments.Length; i++)
            {
                if (parameters[i].ParameterType == typeof(char))
                {
                    arguments[i] = CharAsText(arguments[i], call.Arguments[i]);
                }
            }

            if (method.Name == nameof(string.Replace) && arguments.Length == 2)
            {
                arguments[1] = EmptyIfNull(Sql.ApplyTypeMapping(arguments[1], Sql.TextArgumentMapping(instance!.TypeMapping))!);
            }
        }

        if (instance?.TypeMapping?.Converter is null && arguments.All(a => a.TypeMapping?.Converter is null))
        {
            foreach (var translator in _context.Provider.MethodTranslators)
            {
                if (translator.Translate(instance, method, arguments, Sql) is { } translated)
                {
                    return textOf is not null && Nullable.GetUnderlyingType(textOf.Type) is not null
                        ? EmptyWhenNull(translated)
                        : translated;
                }
            }
        }

        throw TranslationErrors.Untranslatable(
            call,
            NoTranslation(method),
            "Call it on values computed before the query (they are sent as parameters), or on the loaded rows (after ToListAsync()).");
    }

    /// <summary>The text of a <c>Nullable&lt;T&gt;</c>, whose <c>ToString()</c> of null is <c>""</c>.</summary>
    private SqlFunctionExpression EmptyWhenNull(SqlExpression text)
        => Sql.Function("COALESCE", [text, new SqlConstantExpression(string.Empty, typeof(string), text.TypeMapping) { IsInline = true }], typeof(string), text.TypeMapping, isNullable: false);

    /// <summary><c>Replace(x, null)</c> removes the text in .NET, while SQL returns NULL for a NULL argument.</summary>
    private SqlExpression EmptyIfNull(SqlExpression text)
    {
        if (!SqlNullability.IsNullable(text))
        {
            return text;
        }

        var empty = Sql.InlineConstant(string.Empty, typeof(string), text.TypeMapping);
        return text is SqlConstantExpression ? empty : Sql.Function("COALESCE", [text, empty], typeof(string), text.TypeMapping, isNullable: false);
    }

    private static string NoTranslation(MethodInfo method) => $"the method '{method.DeclaringType?.Name}.{method.Name}' has no SQL translation.";

    private static readonly MethodInfo SubstringMethod = typeof(string).GetMethod(nameof(string.Substring), [typeof(int), typeof(int)])!;

    /// <summary>
    /// The distinct characters of a <c>char[]</c> written in the query (<c>new[] { 'a', 'b' }</c>, or a constant array),
    /// in order, as one string; <c>""</c> for <see langword="null"/>; <see langword="null"/> when the array is a captured
    /// value (its contents, and so the translation, could change between executions of one plan).
    /// </summary>
    private static string? LiteralChars(Expression array)
        => array switch
        {
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } init when init.Expressions.All(e => e is ConstantExpression { Value: char })
                => string.Concat(init.Expressions.Select(e => (char)((ConstantExpression)e).Value!).Distinct()),
            ConstantExpression { Value: char[] chars } => string.Concat(chars.Distinct()),
            ConstantExpression { Value: null } => string.Empty,
            _ => null,
        };

    /// <summary>
    /// <c>x.Trim(chars)</c> (or <c>TrimStart</c>/<c>TrimEnd</c>) with the characters as one string: providers translate it
    /// as they translate the one-character form, with the string as the character argument (sent as a parameter, S-5).
    /// With no characters it is <c>x.Trim()</c>.
    /// </summary>
    private SqlExpression TranslateTrimChars(MethodCallExpression call, SqlExpression text, string chars)
    {
        if (text.TypeMapping?.Converter is null)
        {
            SqlExpression[] arguments = chars.Length == 0 ? [] : [new SqlConstantExpression(chars, typeof(string), null)];
            foreach (var translator in _context.Provider.MethodTranslators)
            {
                if (translator.Translate(text, call.Method, arguments, Sql) is { } translated)
                {
                    return translated;
                }
            }
        }

        throw TranslationErrors.Untranslatable(
            call,
            $"the method 'String.{call.Method.Name}' with these characters has no SQL translation for this database.",
            "Call it on values computed before the query (they are sent as parameters), or on the loaded rows (after ToListAsync()).");
    }

    /// <summary>A char argument as a one-character string.</summary>
    private SqlExpression CharAsText(SqlExpression value, Expression argument)
        => value switch
        {
            SqlConstantExpression { Value: char c } => new SqlConstantExpression(c.ToString(), typeof(string), null),
            SqlConstantExpression { Value: null } => new SqlConstantExpression(null, typeof(string), null),
            _ when argument is QueryParameterExpression parameter => DerivedParameter(parameter, "text", typeof(string), v => v.ToString()),
            _ => Sql.Convert(value, typeof(string), _context.SqlFactory.TypeMappingSource.GetMapping(typeof(string))),
        };

    /// <summary>
    /// <c>string.Compare(a, b)</c>: <c>CASE WHEN a = b THEN 0 WHEN a &lt; b THEN -1 ELSE 1 END</c> with C#'s nulls (null sorts
    /// first). The order is the database collation's, as for the other string comparisons.
    /// </summary>
    private SqlExpression CompareStrings(SqlExpression left, SqlExpression right)
    {
        var mapping = left.TypeMapping ?? right.TypeMapping ?? _context.SqlFactory.TypeMappingSource.FindMapping(typeof(string));
        left = Sql.ApplyTypeMapping(left, mapping)!;
        right = Sql.ApplyTypeMapping(right, mapping)!;
        var intMapping = _context.SqlFactory.TypeMappingSource.GetMapping(typeof(int));
        SqlConstantExpression Number(int value) => new(value, typeof(int), intMapping);
        var (leftNullable, rightNullable) = (SqlNullability.IsNullable(left), SqlNullability.IsNullable(right));
        var clauses = new List<CaseWhenClause>();
        if (leftNullable && rightNullable)
        {
            clauses.Add(new CaseWhenClause(Sql.AndAlso(Sql.IsNull(left), Sql.IsNull(right)), Number(0)));
        }

        if (leftNullable)
        {
            clauses.Add(new CaseWhenClause(Sql.IsNull(left), Number(-1)));
        }

        if (rightNullable)
        {
            clauses.Add(new CaseWhenClause(Sql.IsNull(right), Number(1)));
        }

        clauses.Add(new CaseWhenClause(Sql.Equal(left, right), Number(0)));
        clauses.Add(new CaseWhenClause(Sql.LessThan(left, right), Number(-1)));
        return Sql.Case(clauses, Number(1));
    }

    private static Expression UnwrapObjectConversion(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Convert, Method: null } convert && (convert.Type == typeof(object) || convert.Type == typeof(Enum))
            ? convert.Operand
            : expression;

    /// <summary>
    /// The literal of <c>default(T)</c> for <c>x.GetValueOrDefault()</c> (Q-6), written through the mapping of
    /// <paramref name="value"/> (and its value converter), or a translation error when it cannot be written.
    /// </summary>
    private SqlConstantExpression DefaultLiteral(SqlExpression value, Expression call)
    {
        var mapping = value.TypeMapping
                      ?? throw TranslationErrors.Untranslatable(call, $"there is no store type for values of type '{call.Type.Name}'.");

        // A default DateTime is written with the kind its store type takes: UTC for PostgreSQL's timestamptz, unspecified
        // for its timestamp (SQL Server takes both). They are equal in C#.
        var defaultValue = DefaultOf(call.Type);
        var error = LiteralError(mapping, defaultValue is DateTime utc ? defaultValue = DateTime.SpecifyKind(utc, DateTimeKind.Utc) : defaultValue);
        if (error is not null && defaultValue is DateTime unspecified)
        {
            error = LiteralError(mapping, defaultValue = DateTime.SpecifyKind(unspecified, DateTimeKind.Unspecified));
        }

        return error is null
            ? new SqlConstantExpression(defaultValue, call.Type, mapping) { IsInline = true }
            : throw TranslationErrors.Untranslatable(
                call,
                $"the default value of '{call.Type.Name}' cannot be written in SQL for the store type '{mapping.StoreType}' ({error.TrimEnd('.')}).",
                "Pass the value to use instead of null: x.GetValueOrDefault(value), or x ?? value.");
    }

    /// <summary>Why <paramref name="mapping"/> cannot write <paramref name="value"/> as a SQL literal, or <see langword="null"/> when it can.</summary>
    private static string? LiteralError(Storage.TypeMapping mapping, object? value)
    {
        try
        {
            if (mapping.ToProviderValue(value) is string text && text.Contains('\0', StringComparison.Ordinal))
            {
                return "the default value contains a NUL character";
            }

            _ = mapping.GenerateSqlLiteral(value);
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidCastException or FormatException or OverflowException or ArgumentException or NotSupportedException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// A literal result of a COALESCE or CASE cast to its store type when the literal alone would be read as a wider
    /// type: SQL Server types them by their highest-precedence argument, so <c>COALESCE(tinyint, 0)</c> is an
    /// <c>int</c>, which the reader cannot read as a byte (likewise smallint). Other values keep their
    /// literal (that of a float has a cast already).
    /// </summary>
    private SqlExpression TypedLiteral(SqlExpression fallback)
        => fallback is SqlConstantExpression { Value: not null, TypeMapping: { } mapping } constant
           && (mapping.ProviderClrType == typeof(byte) || mapping.ProviderClrType == typeof(sbyte) || mapping.ProviderClrType == typeof(short)
               || mapping.ProviderClrType == typeof(ushort))
            ? Sql.Convert(constant, constant.Type, mapping)
            : fallback;

    /// <summary><c>COALESCE(value, default)</c>: a missing value of a non-nullable type is the type's default.</summary>
    private SqlExpression OrDefaultValue(SqlExpression value, Expression origin)
    {
        value = Sql.ApplyDefaultTypeMapping(value);
        var fallback = TypedLiteral(Sql.ApplyTypeMapping(DefaultLiteral(value, origin), value.TypeMapping)!);
        return Sql.Function("COALESCE", [value, fallback], value.Type, value.TypeMapping, isNullable: false);
    }

    /// <summary><c>default(T)</c> of a value type: its zeroed instance (no constructor runs).</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(
        "Trimming",
        "IL2067",
        Justification = "Only value types (the T of a Nullable<T> in the query) are passed: no constructor is called, and the type is used by the compiled program.")]
    private static object DefaultOf(Type valueType) => RuntimeHelpers.GetUninitializedObject(valueType);

    private static Expression UnwrapSpan(Expression expression)
    {
        while (true)
        {
            switch (expression)
            {
                case MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } implicitCall when implicitCall.Type.IsByRefLike:
                    expression = implicitCall.Arguments[0];
                    continue;
                case UnaryExpression { NodeType: ExpressionType.Convert } convert when convert.Type.IsByRefLike:
                    expression = convert.Operand;
                    continue;
                case NewExpression { Arguments.Count: 1 } @new when @new.Type.IsByRefLike:
                    expression = @new.Arguments[0];
                    continue;
                default:
                    return expression;
            }
        }
    }

    private SqlExpression TranslateHasFlag(MethodCallExpression call)
    {
        var instance = TranslateSql(call.Object!);
        var flagExpression = call.Arguments[0];
        while (flagExpression is UnaryExpression { NodeType: ExpressionType.Convert } convert)
        {
            flagExpression = convert.Operand;
        }

        if (instance.TypeMapping?.Converter is { } converter && converter.ProviderClrType == typeof(string))
        {
            throw TranslationErrors.Untranslatable(call, "HasFlag cannot be translated for an enum stored as text.");
        }

        var flag = TranslateSql(flagExpression);
        var and = Sql.MakeBinary(SqlBinaryOperator.BitwiseAnd, instance, flag, instance.Type);
        return Sql.Equal(and, Sql.ApplyTypeMapping(flag, and.TypeMapping)!);
    }

    // ------------------------------------------------------------------ string matching (QRY-4)

    /// <summary>
    /// <c>Contains</c>/<c>StartsWith</c>/<c>EndsWith</c>: constants become escaped LIKE literals, parameters become a
    /// LIKE pattern parameter computed per execution with wildcards escaped, columns use provider functions.
    /// </summary>
    private SqlExpression TranslateStringMatch(string kind, SqlExpression instance, Expression argument)
    {
        var value = TranslateSql(argument);
        var factory = Sql;
        switch (value)
        {
            case SqlConstantExpression { Value: string or char } constant:
            {
                var text = constant.Value.ToString()!;
                var escaped = factory.EscapeLikePattern(text);
                var pattern = Wrap(kind, escaped);
                var escape = escaped != text ? factory.LikeEscapeCharacter : null;
                return factory.Like(instance, new SqlConstantExpression(pattern, typeof(string), null), escape is null ? null : factory.ApplyTypeMapping(escape, instance.TypeMapping));
            }

            case SqlConstantExpression { Value: null }:
                return new SqlConstantExpression(false, typeof(bool), factory.BoolTypeMapping);

            case SqlParameterExpression parameter:
            {
                var sourceName = parameter.Name;
                var name = sourceName + "_" + kind.ToLowerInvariant();
                var pattern = _context.AddRuntimeParameter(
                    name,
                    typeof(string),
                    (_, values) => values.GetValueOrDefault(sourceName) switch
                    {
                        string s => Wrap(kind, factory.EscapeLikePattern(s)),
                        char c => Wrap(kind, factory.EscapeLikePattern(c.ToString())),
                        _ => null,
                    },
                    parameter.IsNullable);
                var escape = factory.LikeEscapeCharacter;
                return factory.Like(instance, pattern, escape is null ? null : factory.ApplyTypeMapping(escape, instance.TypeMapping));
            }

            default:
            {
                var (i, v) = (factory.ApplyTypeMapping(instance, value.TypeMapping)!, factory.ApplyTypeMapping(value, factory.TextArgumentMapping(instance.TypeMapping))!);
                return kind switch
                {
                    nameof(string.Contains) => factory.StringContains(i, v),
                    nameof(string.StartsWith) => factory.StringStartsWith(i, v),
                    _ => factory.StringEndsWith(i, v),
                };
            }
        }

        static string Wrap(string kind, string escaped)
            => kind switch
            {
                nameof(string.Contains) => "%" + escaped + "%",
                nameof(string.StartsWith) => escaped + "%",
                _ => "%" + escaped,
            };
    }

    // ------------------------------------------------------------------ Contains (QRY-9)

    /// <summary>
    /// <c>collection.Contains(item)</c>: a local collection parameter becomes <c>IN</c> rendered per execution (QRY-9), a
    /// literal array becomes <c>IN</c> with constants (sent as one collection parameter when they could carry user data,
    /// S-5), a query becomes <c>IN (subquery)</c> or <c>EXISTS</c>.
    /// </summary>
    private SqlExpression TranslateContains(Expression source, Expression item, Expression origin)
    {
        source = UnwrapSpan(source);
        while (source is UnaryExpression { NodeType: ExpressionType.Convert } convert)
        {
            source = convert.Operand;
        }

        switch (source)
        {
            case QueryParameterExpression parameter when _context.Model.FindEntityType(item.Type) is { PrimaryKey: { Properties: [var key] } }
                                                         && ResolveOperand(item) is EntityBinding entity:
            {
                // A list of entities: the keys of its elements, read when the query runs.
                var column = entity.Columns[key];
                var keys = _context.AddRuntimeParameter(
                    parameter.Name + "_" + key.Name,
                    column.Type,
                    (_, values) => values.GetValueOrDefault(parameter.Name) is System.Collections.IEnumerable list
                        ? list.Cast<object?>().Select(e => e is null ? null : key.Accessor.GetValue(e)).ToArray()
                        : null,
                    isNullable: false);
                return Sql.In(column, Sql.Parameter(keys.Name, column.Type, column.TypeMapping, isNullable: false));
            }

            case QueryParameterExpression parameter:
            {
                var itemSql = Sql.ApplyDefaultTypeMapping(AsValue(TranslateSql(item)));
                var elementParameter = Sql.Parameter(parameter.Name, itemSql.Type, itemSql.TypeMapping, isNullable: false);
                return Sql.In(itemSql, elementParameter);
            }

            case NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array:
                return ContainsElements(array.Expressions, item, origin);

            case ListInitExpression { NewExpression.Arguments.Count: 0 } list when list.Initializers.All(i => i.Arguments.Count == 1):
                return ContainsElements(list.Initializers.Select(i => i.Arguments[0]).ToList(), item, origin);

            case ConstantExpression { Value: System.Collections.IEnumerable values } and not ConstantExpression { Value: string }:
                return ContainsValues(values.Cast<object?>().ToList(), item);
        }

        var query = TranslateSequence(source);
        return query.Projection is EntityBinding
            ? TranslateContainsEntity(query, item, origin)
            : TranslateContainsSubquery(query, TranslateSql(item), origin);
    }

    /// <summary><c>new[] { x.A, 5 }.Contains(item)</c>: <c>IN</c> for literals only, else an equality per element.</summary>
    private SqlExpression ContainsElements(IReadOnlyList<Expression> elements, Expression item, Expression origin)
        => elements.All(IsLiteral)
            ? ContainsValues(elements.Select(Evaluate).ToList(), item)
            : elements.Select(e => TranslateEquality(item, e, origin)).Aggregate((a, b) => Simplify(Sql.OrElse(a, b)));

    private SqlExpression ContainsValues(List<object?> values, Expression item)
    {
        var itemSql = AsValue(TranslateSql(item));
        var hasNull = values.RemoveAll(v => v is null) > 0;
        SqlExpression result = values.Count == 0
            ? new SqlConstantExpression(false, typeof(bool), Sql.BoolTypeMapping)
            : Sql.In(itemSql, values.Select(v => (SqlExpression)new SqlConstantExpression(v, itemSql.Type, null)).ToList());
        if (hasNull && SqlNullability.IsNullable(itemSql))
        {
            result = result is SqlConstantExpression ? Sql.IsNull(itemSql) : Sql.OrElse(result, Sql.IsNull(itemSql));
        }

        return result;
    }

    private SqlExpression TranslateContainsSubquery(ShapedQuery query, SqlExpression item, Expression origin)
    {
        if (query.Projection is not ScalarBinding scalar)
        {
            throw TranslationErrors.Untranslatable(origin, "Contains over a subquery needs the subquery to select a single value.", "Select the value to compare, e.g. query.Select(o => o.Id).Contains(id).");
        }

        if (!IsBooleanType(item.Type))
        {
            CheckSameConversion(scalar.Sql, item, origin);
        }

        var select = query.Select;
        if (select.Limit is null && select.Offset is null)
        {
            select = select.WithOrderings([]);
        }

        // A condition or a bit is not comparable with a boolean stored as 0/1: Equal below compares both as conditions.
        var isMixedBoolean = IsBooleanType(item.Type) && item.TypeMapping is not null && scalar.Sql.TypeMapping?.Converter is not null;
        if (!SqlNullability.IsNullable(item) && !SqlNullability.IsNullable(scalar.Sql) && item.TypeMapping?.Converter is null && !isMixedBoolean)
        {
            var mapped = Sql.ApplyTypeMapping(item, scalar.Sql.TypeMapping)!;
            return Sql.In(mapped, select.WithProjections([new ProjectionExpression(Sql.ApplyDefaultTypeMapping(scalar.Sql), string.Empty)]).WithAlias(null).WithTags([]));
        }

        if (select.Limit is not null || select.Offset is not null || select.IsDistinct || select.GroupBy.Count > 0)
        {
            query = Pushdown(query);
            scalar = (ScalarBinding)query.Projection;
            select = query.Select;
        }

        select = select.WithPredicate(Sql.AndAlsoOptional(select.Predicate, Equal(scalar.Sql, item)));
        return Sql.Exists(select.WithProjections([]).WithOrderings([]).WithAlias(null).WithTags([]));
    }

    // ------------------------------------------------------------------ subqueries

    private SqlExpression TranslateSequenceMethod(MethodCallExpression call)
    {
        var name = call.Method.Name;
        if (name == nameof(Enumerable.Contains) && call.Arguments.Count == 2)
        {
            var source = UnwrapSpan(call.Arguments[0]);
            if (source is QueryParameterExpression or NewArrayExpression or ListInitExpression or ConstantExpression
                || (Resolve(source) is not (CollectionNavigationBinding or GroupJoinBinding or GroupingBinding) && !IsQueryExpression(source)))
            {
                return TranslateContains(source, call.Arguments[1], call);
            }
        }

        if (name is nameof(Enumerable.Any) or nameof(Enumerable.All) && IsLocalCollection(call.Arguments[0]) && TranslateLocalAnyAll(call) is { } membership)
        {
            return membership;
        }

        if (IsGroupingChain(call.Arguments[0]))
        {
            return TranslateGroupingAggregate(call);
        }

        if (!IsScalarType(call.Type) && IsSingleResultOperator(name))
        {
            return TranslateSql(Resolve(call));
        }

        var query = TranslateSequence(call);
        return ToScalarSql(query, call);
    }

    private static bool IsLocalCollection(Expression source)
        => UnwrapSpan(source) is QueryParameterExpression or NewArrayExpression or ListInitExpression or ConstantExpression;

    /// <summary>
    /// <c>list.Any(x => x == value)</c> is <c>list.Contains(value)</c>, and <c>list.All(x => x != value)</c> is its
    /// negation. Returns <see langword="null"/> for other conditions.
    /// </summary>
    private SqlExpression? TranslateLocalAnyAll(MethodCallExpression call)
    {
        if (!IsLambda(call, 1, 1))
        {
            return null;
        }

        var lambda = GetLambda(call, 1);
        var element = lambda.Parameters[0];
        var body = lambda.Body;
        var isAll = call.Method.Name == nameof(Enumerable.All);
        if (isAll && body is UnaryExpression { NodeType: ExpressionType.Not } not)
        {
            (body, isAll) = (not.Operand, false);
            return Membership(ExpressionType.Equal) is { } negated ? Negate(negated) : null;
        }

        var contains = Membership(isAll ? ExpressionType.NotEqual : ExpressionType.Equal);
        return contains is not null && isAll ? Negate(contains) : contains;

        SqlExpression? Membership(ExpressionType comparison)
        {
            var (left, right) = body switch
            {
                BinaryExpression binary when binary.NodeType == comparison => (binary.Left, binary.Right),
                MethodCallExpression { Method.Name: nameof(Equals), Object: { } instance, Arguments.Count: 1 } equals when comparison == ExpressionType.Equal
                    => (instance, UnwrapObjectConversion(equals.Arguments[0])),
                MethodCallExpression { Method: { Name: nameof(Equals), IsStatic: true }, Arguments.Count: 2 } equals when comparison == ExpressionType.Equal
                    => (UnwrapObjectConversion(equals.Arguments[0]), UnwrapObjectConversion(equals.Arguments[1])),
                _ => (null, null),
            };
            if (left is null || right is null)
            {
                return null;
            }

            // The compiler converts both sides to one type: (int?)x == c.OptionalRank, (int)x == (int)c.Status.
            var value = StripTo(left, e => e == element) is not null ? right : StripTo(right, e => e == element) is not null ? left : null;
            value = value is null ? null : StripTo(value, e => (Nullable.GetUnderlyingType(e.Type) ?? e.Type) == (Nullable.GetUnderlyingType(element.Type) ?? element.Type));
            return value is null || ReferenceFinder.Contains(value, element) ? null : TranslateContains(call.Arguments[0], value, call);
        }
    }

    /// <summary>The first operand <paramref name="found"/> accepts under casts that keep the value, or null.</summary>
    private static Expression? StripTo(Expression expression, Func<Expression, bool> found)
    {
        while (!found(expression))
        {
            if (expression is not UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert
                || (UnwrapEnum(convert) is null
                    && (Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type) is var from
                    && (Nullable.GetUnderlyingType(convert.Type) ?? convert.Type) is var to
                    && (from != to || convert.Type == from) // (int)optional throws for null
                    && !IsWidening(from, to)))
            {
                return null;
            }

            expression = convert.Operand;
        }

        return expression;
    }

    private sealed class ReferenceFinder(Expression target) : ExpressionVisitor
    {
        private bool _found;

        public static bool Contains(Expression expression, Expression target)
        {
            var finder = new ReferenceFinder(target);
            finder.Visit(expression);
            return finder._found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= ReferenceEquals(node, target);
            return _found ? node : base.Visit(node);
        }

        protected override Expression VisitExtension(Expression node) => node;
    }

    private static bool IsQueryExpression(Expression expression)
        => expression switch
        {
            EntityQueryRootExpression => true,
            MethodCallExpression call => (IsSequenceOperator(call.Method) || call.Method.DeclaringType == typeof(MicroQueryableExtensions))
                                         && call.Arguments.Count > 0 && IsQueryExpression(call.Arguments[0]),
            UnaryExpression { NodeType: ExpressionType.Convert } convert => IsQueryExpression(convert.Operand),
            _ => false,
        };

    /// <summary>Turns a single-value query into SQL: a scalar subquery, or the scalar itself (EXISTS) when it has no FROM.</summary>
    private SqlExpression ToScalarSql(ShapedQuery query, Expression origin)
    {
        switch (query.Cardinality)
        {
            case ResultCardinality.Scalar:
            {
                var scalar = (ScalarBinding)query.Projection;
                if (query.Select.Tables.Count == 0)
                {
                    return scalar.Sql;
                }

                var sql = Sql.ApplyDefaultTypeMapping(scalar.Sql);
                return new ScalarSubqueryExpression(query.Select.WithProjections([new ProjectionExpression(sql, string.Empty)]).WithAlias(null).WithTags([]), scalar.Type, sql.TypeMapping);
            }

            case ResultCardinality.Enumerable:
                throw TranslationErrors.Untranslatable(
                    origin,
                    "a collection cannot be used as a value.",
                    "Use an aggregate (Any, Count, Sum, ...), or project it with ToList() in the final Select.");

            default:
            {
                if (query.Projection is not ScalarBinding scalar)
                {
                    throw TranslationErrors.Untranslatable(origin, "only scalar results of a subquery can be used here.", "Select a property, e.g. .Select(o => o.Total).FirstOrDefault().");
                }

                var sql = Sql.ApplyDefaultTypeMapping(scalar.Sql);
                var select = query.Select.WithLimit(Sql.Constant(1, typeof(int)));
                var value = new ScalarSubqueryExpression(select.WithProjections([new ProjectionExpression(sql, string.Empty)]).WithAlias(null).WithTags([]), scalar.Type, sql.TypeMapping);

                // FirstOrDefault() over numbers, dates, ... without an element is 0, not null.
                return query.Cardinality is ResultCardinality.FirstOrDefault or ResultCardinality.SingleOrDefault
                       && origin is MethodCallExpression { Type: { IsValueType: true } type } && Nullable.GetUnderlyingType(type) is null && type == scalar.Type
                    ? OrDefaultValue(value, origin)
                    : value;
            }
        }
    }

    /// <summary>
    /// A single entity (or anonymous object) from a correlated subquery used through its members
    /// (<c>c.Orders.OrderBy(o => o.CreatedAt).First().Total</c>): joined with OUTER APPLY / LEFT JOIN LATERAL.
    /// </summary>
    private Expression TranslateSingleResultReference(MethodCallExpression call)
    {
        var query = TranslateSequence(call);
        // A subquery over another set (db.Customers.First(c => c.Id == o.CustomerId)) attaches to the query of the
        // outer row it is correlated with: the innermost one, whose joins can also read the rows around it.
        var owner = (_rowOwner is { } row && ReadsRowsOf(query, row) ? row : null) ?? FindOwner(call.Arguments[0]) ?? FindCorrelatedOwner(call) ?? _rowOwner
                    ?? throw TranslationErrors.Untranslatable(
                        call,
                        "this single-result subquery is not correlated with the outer query.",
                        "Run it as a separate query before this one, or select the value in the subquery: db.X.Where(...).Select(x => x.Name).First().");
        if (query.Projection is ScalarBinding)
        {
            return new ScalarBinding(ToScalarSql(query, call), call.Type);
        }

        query.Select = query.Select.WithLimit(Sql.Constant(1, typeof(int)));
        var pushed = Pushdown(query, keepOrderings: false);
        pushed.Projection = NullWhenMissing(pushed);
        owner.Select = owner.Select.WithTables([.. owner.Select.Tables, new JoinExpression(JoinType.OuterApply, pushed.Select.Tables[0], null)]);
        return MakeNullable(ReplaceOwner(pushed.Projection, owner));
    }

    /// <summary>Whether <paramref name="subquery"/> reads a column of a table in the FROM clause of <paramref name="query"/>.</summary>
    private static bool ReadsRowsOf(ShapedQuery subquery, ShapedQuery query)
    {
        var finder = new OuterColumnFinder(AliasesOf(query.Select));
        finder.Visit(subquery.Select);
        new ProjectionSqlVisitor(finder).Visit(subquery.Projection);
        return finder.Found;
    }

    /// <summary>
    /// The single-result subquery a member chain starts from (<c>db.Orders.First(...).Customer.City</c>), when it refers to
    /// nothing of the outer query.
    /// </summary>
    private MethodCallExpression? FindUncorrelatedSingleResult(MemberExpression member)
    {
        Expression? root = member;
        while (root is MemberExpression or UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs })
        {
            root = root is MemberExpression m ? m.Expression : ((UnaryExpression)root).Operand;
        }

        return root is MethodCallExpression call && IsSequenceOperator(call.Method) && IsSingleResultOperator(call.Method.Name)
               && !IsScalarType(call.Type) && IsQueryExpression(call) && !BindingFinder.Contains(call)
            ? call
            : null;
    }

    /// <summary>The value of a member chain over an uncorrelated single-result subquery, read inside the subquery.</summary>
    private ScalarBinding TranslateSingleResultValue(MemberExpression member, MethodCallExpression call)
    {
        var query = TranslateSequence(call);
        var value = TranslateSql(new NodeReplacer(call, query.Projection).Visit(member)!);
        query.Projection = new ScalarBinding(value, member.Type);
        return new ScalarBinding(ToScalarSql(query, call), member.Type);
    }

    private sealed class NodeReplacer(Expression node, Expression replacement) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? expression) => ReferenceEquals(expression, node) ? replacement : base.Visit(expression);
    }

    private sealed class BindingFinder : ExpressionVisitor
    {
        private bool _found;

        public static bool Contains(Expression expression)
        {
            var finder = new BindingFinder();
            finder.Visit(expression);
            return finder._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is BindingExpression;
            return node;
        }
    }

    /// <summary>The query owning the outer entity a correlated subquery starts from.</summary>
    private ShapedQuery? FindOwner(Expression source)
    {
        while (true)
        {
            switch (Resolve(source))
            {
                case CollectionNavigationBinding navigation:
                    return navigation.Parent.Owner;
                case GroupJoinBinding group:
                    return FindEntityOwner(group.OuterKey);
                case MethodCallExpression call when call.Arguments.Count > 0:
                    source = call.Arguments[0];
                    continue;
                default:
                    return null;
            }
        }
    }

    /// <summary>The one outer query whose entities <paramref name="expression"/> refers to; <see langword="null"/> when none or several.</summary>
    private static ShapedQuery? FindCorrelatedOwner(Expression expression)
    {
        var finder = new OwnerFinder();
        finder.Visit(expression);
        return finder.Ambiguous ? null : finder.Owner;
    }

    private static ShapedQuery? FindEntityOwner(Expression expression)
    {
        var finder = new OwnerFinder();
        finder.Visit(expression);
        return finder.Owner;
    }

    private sealed class OwnerFinder : ExpressionVisitor
    {
        public ShapedQuery? Owner { get; private set; }

        /// <summary>Entities of more than one query were found.</summary>
        public bool Ambiguous { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (node is EntityBinding entity)
            {
                Owner ??= entity.Owner;
                Ambiguous |= !ReferenceEquals(Owner, entity.Owner);
                return node;
            }

            return base.Visit(node);
        }

        protected override Expression VisitExtension(Expression node) => node;
    }

    // ------------------------------------------------------------------ GroupBy aggregates

    private bool IsGroupingChain(Expression expression)
    {
        while (true)
        {
            if (Resolve(expression) is GroupingBinding)
            {
                return true;
            }

            if (expression is MethodCallExpression call && IsSequenceOperator(call.Method)
                && call.Method.Name is nameof(Enumerable.Where) or nameof(Enumerable.Select) or nameof(Enumerable.Distinct) or nameof(Enumerable.AsEnumerable))
            {
                expression = call.Arguments[0];
                continue;
            }

            return false;
        }
    }

    /// <summary>
    /// The elements a chain of operators on a group leaves. <paramref name="computed"/>: they were computed from distinct
    /// values, so equal ones count several times, which DISTINCT inside the aggregate can't express.
    /// </summary>
    private void ParseGroupingChain(Expression expression, out GroupingBinding group, out Expression element, out SqlExpression? predicate, out bool distinct, out bool computed)
    {
        if (Resolve(expression) is GroupingBinding grouping)
        {
            group = grouping;
            element = grouping.Element;
            predicate = null;
            distinct = false;
            computed = false;
            return;
        }

        var call = (MethodCallExpression)expression;
        ParseGroupingChain(call.Arguments[0], out group, out element, out predicate, out distinct, out computed);
        switch (call.Method.Name)
        {
            case nameof(Enumerable.Where):
                predicate = Sql.AndAlsoOptional(predicate, TranslatePredicate(Bind(GetLambda(call, 1), element)));
                break;
            case nameof(Enumerable.Select):
                computed |= distinct && !IsIdentity(GetLambda(call, 1));
                element = TranslateProjection(Bind(GetLambda(call, 1), element));
                break;
            case nameof(Enumerable.Distinct) when group.HasDistinctElements && ReferenceEquals(element, group.Element):
                break;
            case nameof(Enumerable.Distinct):
                distinct = true;
                computed = false;
                break;
        }
    }

    private static bool IsIdentity(LambdaExpression lambda) => lambda.Body == lambda.Parameters[0];

    /// <summary>Aggregates over the rows of a group: <c>g.Count()</c>, <c>g.Count(pred)</c>, <c>g.Sum(x => …)</c>, <c>g.Where(…).Max(…)</c>.</summary>
    private SqlExpression TranslateGroupingAggregate(MethodCallExpression call)
    {
        ParseGroupingChain(call.Arguments[0], out var group, out var element, out var predicate, out var distinct, out var computed);
        var name = call.Method.Name;
        if ((computed && name is nameof(Enumerable.Count) or nameof(Enumerable.LongCount))
            || (name is nameof(Enumerable.Sum) or nameof(Enumerable.Average) && (computed || (distinct && call.Arguments.Count == 2 && !IsIdentity(GetLambda(call, 1))))))
        {
            throw TranslationErrors.Untranslatable(
                call,
                "a value computed after Distinct() on the elements of a group cannot be aggregated.",
                "Compute the value before Distinct() if equal results should count once, or load the distinct values and aggregate them on the client.");
        }

        switch (name)
        {
            case nameof(Enumerable.Count) or nameof(Enumerable.LongCount) or nameof(Enumerable.Any):
            {
                if (call.Arguments.Count == 2)
                {
                    predicate = Sql.AndAlsoOptional(predicate, TranslatePredicate(Bind(GetLambda(call, 1), element)));
                }

                SqlExpression count;
                if (distinct)
                {
                    var value = ElementValue(element, call);
                    count = Sql.Count(name == nameof(Enumerable.LongCount), predicate is null ? value : CaseWhen(predicate, value), distinct: true);
                    if (SqlNullability.IsNullable(value))
                    {
                        // COUNT(DISTINCT x) skips NULL, but LINQ's Distinct().Count() counts it as one more value (Q-12).
                        var isNull = predicate is null ? (SqlExpression)Sql.IsNull(value) : Sql.AndAlso(predicate, Sql.IsNull(value));
                        var one = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
                        var nullSeen = Sql.Function("MAX", [Sql.Case([new CaseWhenClause(isNull, one)], Sql.ApplyDefaultTypeMapping(Sql.Constant(0)))], typeof(int), one.TypeMapping, isNullable: false);
                        count = Sql.MakeBinary(SqlBinaryOperator.Add, count, nullSeen, count.Type);
                    }
                }
                else
                {
                    // In a lambda over other rows than the groups, the count is written inside a subquery.
                    var isNested = _rows is not null && !ReferenceEquals(_rows.Projection, group);
                    count = predicate is null
                        ? Sql.Count(name == nameof(Enumerable.LongCount), isNested ? group.RowMarker : null)
                        : Sql.Count(name == nameof(Enumerable.LongCount), CaseWhen(predicate, Sql.ApplyDefaultTypeMapping(Sql.Constant(1))));
                }

                return name == nameof(Enumerable.Any) ? Sql.GreaterThan(count, Sql.Constant(0, typeof(int))) : count;
            }

            case nameof(Enumerable.All) when call.Arguments.Count == 2:
            {
                // No row of the group fails the condition: COUNT(CASE WHEN cond THEN NULL ELSE 1 END) = 0 (a NULL
                // condition fails, as C# reads it as false).
                var condition = TranslatePredicate(Bind(GetLambda(call, 1), element));
                var one = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
                SqlExpression failing = Sql.Case([new CaseWhenClause(condition, new SqlConstantExpression(null, typeof(int), one.TypeMapping))], one);
                if (predicate is not null)
                {
                    failing = CaseWhen(predicate, failing);
                }

                return Sql.Equal(Sql.Count(isLong: false, failing), Sql.Constant(0, typeof(int)));
            }

            case nameof(Enumerable.Sum) or nameof(Enumerable.Min) or nameof(Enumerable.Max) or nameof(Enumerable.Average):
            {
                var valueExpression = call.Arguments.Count == 2 ? TranslateProjection(Bind(GetLambda(call, 1), element)) : element;
                var value = ElementValue(valueExpression, call);
                if (predicate is not null)
                {
                    value = CaseWhen(predicate, value);
                }

                // MIN and MAX of distinct values are those of all values (DISTINCT cannot be inside the cast a boolean needs).
                if (distinct && name is nameof(Enumerable.Sum) or nameof(Enumerable.Average))
                {
                    value = new SqlTemplateExpression("DISTINCT {0}", [Sql.ApplyDefaultTypeMapping(value)], value.Type, value.TypeMapping);
                }

                return CreateAggregate(name, value, call.Type, call).Sql;
            }

            default:
                throw TranslationErrors.Untranslatable(
                    call,
                    $"'{name}' cannot be applied to the elements of a group.",
                    "Use Count, LongCount, Sum, Min, Max, Average, Any or All on groups.");
        }
    }

    private SqlExpression ElementValue(Expression element, Expression origin)
        => element is ScalarBinding scalar
            ? scalar.Sql
            : TryTranslateSql(element, out var sql, out var reason) ? sql! : throw TranslationErrors.Untranslatable(origin, $"the aggregated value must be a scalar, but {reason}");

    private CaseExpression CaseWhen(SqlExpression predicate, SqlExpression value)
        => Sql.Case([new CaseWhenClause(predicate, Sql.ApplyDefaultTypeMapping(value))], null);
}

/// <summary>An internal control-flow exception that must not be swallowed by "try to translate" helpers.</summary>
internal sealed class QueryInternalException(string message) : InvalidOperationException(message);
