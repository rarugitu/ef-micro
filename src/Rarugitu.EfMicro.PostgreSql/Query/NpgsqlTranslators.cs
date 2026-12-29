using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.PostgreSql.Storage;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.PostgreSql.Query;

/// <summary>
/// PostgreSQL translations of string, <see cref="Math"/>, date/time, <see cref="Guid"/> and <see cref="Convert"/> members (QRY-4).
/// </summary>
[Experimental("EFMICRO001")]
public sealed class NpgsqlTranslators : IMethodCallTranslator, IMemberTranslator
{
    public static readonly NpgsqlTranslators Instance = new();

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory f)
    {
        var type = method.DeclaringType;
        var name = method.Name;
        if (type == typeof(string))
        {
            return TranslateString(instance, name, arguments, f);
        }

        if (type == typeof(Math) || type == typeof(MathF) || (type == typeof(decimal) && method.IsStatic))
        {
            return TranslateMath(name, arguments, method.ReturnType, f);
        }

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly))
        {
            return instance is null ? null : TranslateAdd(instance, type, name, arguments, f);
        }

        if (type == typeof(Guid) && name == nameof(Guid.NewGuid))
        {
            return f.Function("gen_random_uuid", [], typeof(Guid), isNullable: false);
        }

        if (type == typeof(Convert) && arguments.Count == 1 && ConvertTarget(name) is { } target)
        {
            // Convert.ToInt32(decimal/double) rounds half to even; a CAST truncates or rounds half away from zero.
            var value = arguments[0];
            var valueType = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
            if ((target == typeof(int) || target == typeof(long) || target == typeof(short) || target == typeof(byte))
                && (valueType == typeof(decimal) || valueType == typeof(double) || valueType == typeof(float)))
            {
                value = f.RoundHalfToEven(value);
            }
            else if (valueType == typeof(bool) && target != typeof(int) && target != typeof(bool) && target != typeof(string))
            {
                // PostgreSQL casts booleans to integer only.
                value = f.Convert(value, typeof(int));
            }
            else if (target == typeof(bool) && valueType != typeof(bool) && valueType != typeof(string))
            {
                // And only integer to boolean.
                return new SqlBinaryExpression(SqlBinaryOperator.NotEqual, f.ApplyDefaultTypeMapping(value), f.Constant(0, typeof(int)), typeof(bool), f.BoolTypeMapping);
            }

            return f.Convert(value, target);
        }

        if (name == nameof(ToString) && arguments.Count == 0 && instance is not null && instance.Type != typeof(string) && !instance.Type.IsEnum)
        {
            return f.Convert(instance, typeof(string), f.TypeMappingSource.GetMapping(typeof(string)));
        }

        return null;
    }

    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, SqlExpressionFactory f)
    {
        if (instance is null)
        {
            return null;
        }

        var type = member.DeclaringType;
        if (type == typeof(string) && member.Name == nameof(string.Length))
        {
            return f.Function("length", [instance], typeof(int));
        }

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly))
        {
            instance = f.ApplyDefaultTypeMapping(instance);

            // timestamptz values are read in UTC (the session time zone is irrelevant for DateTime with Kind UTC).
            var source = type == typeof(DateTime) || type == typeof(DateTimeOffset) ? AtUtc(instance) : instance;
            return member.Name switch
            {
                "Year" => DatePart("year", source, f),
                "Month" => DatePart("month", source, f),
                "Day" => DatePart("day", source, f),
                "Hour" => DatePart("hour", source, f),
                "Minute" => DatePart("minute", source, f),
                "Second" => new SqlTemplateExpression("floor(date_part('second', {0}))::int", [source], typeof(int), f.TypeMappingSource.GetMapping(typeof(int))),
                "Millisecond" => new SqlTemplateExpression("(floor(date_part('millisecond', {0}))::int % 1000)", [source], typeof(int), f.TypeMappingSource.GetMapping(typeof(int))),
                "DayOfYear" => DatePart("doy", source, f),
                "DayOfWeek" => new SqlTemplateExpression("date_part('dow', {0})::int", [source], typeof(DayOfWeek), f.TypeMappingSource.GetMapping(typeof(DayOfWeek))),
                // The form with a time zone takes a timestamptz: it would read other types in the time zone of the session.
                // date_trunc of a date is a timestamptz too, hence the cast.
                "Date" when type == typeof(DateTime) => new SqlTemplateExpression(
                    NpgsqlTypeMappingSource.IsTimestampTz(instance.TypeMapping) ? "date_trunc('day', {0}, 'UTC')" : "date_trunc('day', {0}::timestamp)",
                    [instance],
                    typeof(DateTime),
                    instance.TypeMapping),
                "Date" when type == typeof(DateTimeOffset) => new SqlTemplateExpression("date_trunc('day', {0}, 'UTC')", [instance], typeof(DateTime), f.TypeMappingSource.GetMapping(typeof(DateTime))),
                "UtcDateTime" when type == typeof(DateTimeOffset) => new SqlTemplateExpression("{0}", [instance], typeof(DateTime), f.TypeMappingSource.GetMapping(typeof(DateTime))),
                _ => null,
            };

            SqlExpression AtUtc(SqlExpression timestamp)
                => NpgsqlTypeMappingSource.IsTimestampTz(timestamp.TypeMapping)
                    ? new SqlTemplateExpression("{0} AT TIME ZONE 'UTC'", [timestamp], timestamp.Type, timestamp.TypeMapping)
                    : timestamp;
        }

        return null;
    }

    private static SqlExpression DatePart(string part, SqlExpression instance, SqlExpressionFactory f)
        => new SqlTemplateExpression("date_part('" + part + "', {0})::int", [instance], typeof(int), f.TypeMappingSource.GetMapping(typeof(int)));

    private static SqlExpression? TranslateAdd(SqlExpression instance, Type type, string name, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory f)
    {
        var unit = name switch
        {
            "AddYears" => "years",
            "AddMonths" => "months",
            "AddDays" => "days",
            "AddHours" => "hours",
            "AddMinutes" => "mins",
            "AddSeconds" => "secs",
            "AddMilliseconds" => "secs",
            _ => null,
        };
        if (unit is null || arguments.Count != 1)
        {
            return null;
        }

        instance = f.ApplyDefaultTypeMapping(instance);
        var amount = f.ApplyDefaultTypeMapping(arguments[0] is SqlConstantExpression { Value: double d } && d == Math.Floor(d) && Math.Abs(d) <= int.MaxValue && name != "AddMilliseconds"
            ? f.Constant((int)d, typeof(int))
            : arguments[0]);

        // make_interval's whole units are integers; a fractional amount (C#'s AddDays(1.4)) is converted to seconds so the
        // fraction is kept, as in .NET.
        var template = name switch
        {
            "AddMilliseconds" => "{1} + make_interval(secs => {0} / 1000.0)",
            "AddSeconds" => "{1} + make_interval(secs => {0})",
            _ when amount.Type == typeof(int) => "{1} + make_interval(" + unit + " => {0})",
            "AddDays" => "{1} + make_interval(secs => {0} * 86400)",
            "AddHours" => "{1} + make_interval(secs => {0} * 3600)",
            "AddMinutes" => "{1} + make_interval(secs => {0} * 60)",
            _ => "{1} + make_interval(" + unit + " => {0}::int)",
        };
        if (type == typeof(DateOnly))
        {
            template = "CAST(" + template + " AS date)";
        }
        else if (type == typeof(TimeOnly))
        {
            return name is "AddHours" or "AddMinutes"
                ? new SqlTemplateExpression(template, [amount, instance], instance.Type, instance.TypeMapping)
                : null;
        }

        var isCalendarUnit = unit is "years" or "months" or "days" && (unit != "days" || amount.Type == typeof(int));
        if (isCalendarUnit && NpgsqlTypeMappingSource.IsTimestampTz(instance.TypeMapping))
        {
            // Days, months and years are counted in the time zone of the session: in UTC here, as in .NET.
            return NpgsqlSqlExpressionFactory.AddInUtc(instance, amount, "+ make_interval(" + unit + " => {1})");
        }

        // A date column with a time added has a time.
        var mapping = type == typeof(DateTime) && !isCalendarUnit && NpgsqlTypeMappingSource.IsDate(instance.TypeMapping)
            ? NpgsqlDateTimeTypeMapping.AnyKindTimestamp
            : instance.TypeMapping;
        return new SqlTemplateExpression(template, [amount, instance], instance.Type, mapping);
    }

    private static SqlExpression? TranslateString(SqlExpression? instance, string name, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory f)
    {
        if (instance is null)
        {
            return name switch
            {
                nameof(string.IsNullOrEmpty) when arguments.Count == 1
                    => f.OrElse(f.IsNull(arguments[0]), f.Equal(arguments[0], f.Constant(string.Empty, typeof(string), arguments[0].TypeMapping))),
                nameof(string.IsNullOrWhiteSpace) when arguments.Count == 1
                    => f.OrElse(
                        f.IsNull(arguments[0]),
                        f.Equal(f.Function("btrim", [arguments[0], f.Fragment("E' \\t\\n\\r'")], typeof(string), arguments[0].TypeMapping), f.Constant(string.Empty, typeof(string), arguments[0].TypeMapping))),
                _ => null,
            };
        }

        var mapping = instance.TypeMapping;
        switch (name)
        {
            case nameof(string.ToUpper) or nameof(string.ToUpperInvariant) when arguments.Count == 0:
                return f.Function("upper", [instance], typeof(string), mapping);
            case nameof(string.ToLower) or nameof(string.ToLowerInvariant) when arguments.Count == 0:
                return f.Function("lower", [instance], typeof(string), mapping);
            case nameof(string.Trim) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                return f.Function("btrim", [instance, f.ApplyTypeMapping(arguments[0], mapping)!], typeof(string), mapping);
            case nameof(string.TrimStart) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                return f.Function("ltrim", [instance, f.ApplyTypeMapping(arguments[0], mapping)!], typeof(string), mapping);
            case nameof(string.TrimEnd) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                return f.Function("rtrim", [instance, f.ApplyTypeMapping(arguments[0], mapping)!], typeof(string), mapping);
            case nameof(string.Trim) when arguments.Count == 0:
                return f.Function("btrim", [instance], typeof(string), mapping);
            case nameof(string.TrimStart) when arguments.Count == 0:
                return f.Function("ltrim", [instance], typeof(string), mapping);
            case nameof(string.TrimEnd) when arguments.Count == 0:
                return f.Function("rtrim", [instance], typeof(string), mapping);
            case nameof(string.Substring) when arguments.Count == 1:
                return f.Function("substring", [instance, PlusOne(arguments[0], f)], typeof(string), mapping);
            case nameof(string.Substring) when arguments.Count == 2:
                return f.Function("substring", [instance, PlusOne(arguments[0], f), arguments[1]], typeof(string), mapping);
            case nameof(string.Replace) when arguments.Count == 2 && arguments[0].Type == typeof(string):
                return f.Function("replace", [instance, f.ApplyTypeMapping(arguments[0], mapping)!, f.ApplyTypeMapping(arguments[1], mapping)!], typeof(string), mapping);
            case nameof(string.IndexOf) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                return f.MakeBinary(SqlBinaryOperator.Subtract, f.Function("strpos", [instance, f.ApplyTypeMapping(arguments[0], mapping)!], typeof(int)), f.Constant(1, typeof(int)), typeof(int));
            default:
                return null;
        }
    }

    private static SqlExpression PlusOne(SqlExpression start, SqlExpressionFactory f)
        => start is SqlConstantExpression { Value: int value }
            ? f.Constant(value + 1, typeof(int))
            : f.MakeBinary(SqlBinaryOperator.Add, start, f.Constant(1, typeof(int)), typeof(int));

    private static SqlExpression? TranslateMath(string name, IReadOnlyList<SqlExpression> arguments, Type returnType, SqlExpressionFactory f)
    {
        // floor, round, sqrt, … of a real are double precision, which cannot be read as a float.
        var result = TranslateMathFunction(name, arguments, returnType, f);
        return result is SqlFunctionExpression { Name: not ("abs" or "GREATEST" or "LEAST") } or SqlTemplateExpression
               && result.TypeMapping is { } mapping && mapping.ProviderClrType == typeof(float)
            ? f.Convert(result, returnType, mapping)
            : result;
    }

    private static SqlExpression? TranslateMathFunction(string name, IReadOnlyList<SqlExpression> arguments, Type returnType, SqlExpressionFactory f)
    {
        var first = arguments.Count > 0 ? f.ApplyDefaultTypeMapping(arguments[0]) : null;
        switch (name)
        {
            case nameof(Math.Abs) when arguments.Count == 1:
                return f.Function("abs", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Floor) when arguments.Count == 1:
                return f.Function("floor", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Ceiling) when arguments.Count == 1:
                return f.Function("ceiling", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Round) when arguments.Count == 1:
                return f.Function("round", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Round) when arguments.Count == 2 && arguments[1].Type == typeof(int) && first!.Type == typeof(decimal):
                return f.Function("round", [first, arguments[1]], returnType, first.TypeMapping);
            case nameof(Math.Round) when arguments.Count == 2 && arguments[1].Type == typeof(int):
                return new SqlTemplateExpression("round({0}::numeric, {1})::double precision", [first!, arguments[1]], returnType, first!.TypeMapping);
            case nameof(Math.Truncate) when arguments.Count == 1:
                return f.Function("trunc", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Max) when arguments.Count == 2:
                return f.Function("GREATEST", [arguments[0], arguments[1]], returnType, arguments[0].TypeMapping ?? arguments[1].TypeMapping);
            case nameof(Math.Min) when arguments.Count == 2:
                return f.Function("LEAST", [arguments[0], arguments[1]], returnType, arguments[0].TypeMapping ?? arguments[1].TypeMapping);
            case nameof(Math.Sqrt) when arguments.Count == 1:
                return f.Function("sqrt", [first!], returnType);
            case nameof(Math.Pow) when arguments.Count == 2:
                return f.Function("power", [first!, arguments[1]], returnType);
            case nameof(Math.Sign) when arguments.Count == 1:
                return new SqlTemplateExpression("sign({0})::int", [first!], typeof(int), f.TypeMappingSource.GetMapping(typeof(int)));
            default:
                return null;
        }
    }

    private static Type? ConvertTarget(string name)
        => name switch
        {
            nameof(Convert.ToInt32) => typeof(int),
            nameof(Convert.ToInt64) => typeof(long),
            nameof(Convert.ToInt16) => typeof(short),
            nameof(Convert.ToDecimal) => typeof(decimal),
            nameof(Convert.ToDouble) => typeof(double),
            nameof(Convert.ToBoolean) => typeof(bool),
            nameof(Convert.ToString) => typeof(string),
            _ => null,
        };
}
