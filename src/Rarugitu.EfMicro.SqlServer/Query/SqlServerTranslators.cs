using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Storage;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.SqlServer.Query;

/// <summary>
/// T-SQL translations of string, <see cref="Math"/>, date/time, <see cref="Guid"/> and <see cref="Convert"/> members (QRY-4).
/// The list is documented in docs/providers.md.
/// </summary>
[Experimental("EFMICRO001")]
public sealed class SqlServerTranslators : IMethodCallTranslator, IMemberTranslator
{
    public static readonly SqlServerTranslators Instance = new();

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
            return instance is null ? null : TranslateDateAdd(instance, name, arguments, f);
        }

        if (type == typeof(Guid) && name == nameof(Guid.NewGuid))
        {
            return f.Function("NEWID", [], typeof(Guid), isNullable: false);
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
            else if (target == typeof(decimal) && valueType == typeof(decimal))
            {
                // CAST(x AS decimal(18,2)), the type of an unconfigured decimal, would round it.
                return value;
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
            return f.Convert(f.Function("LEN", [instance], typeof(int)), typeof(int));
        }

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly))
        {
            instance = f.ApplyDefaultTypeMapping(instance);
            var withTime = WithTime(instance, "hour", f);
            return member.Name switch
            {
                "Year" => DatePart("year", instance, f),
                "Month" => DatePart("month", instance, f),
                "Day" => DatePart("day", instance, f),
                "Hour" => DatePart("hour", withTime, f),
                "Minute" => DatePart("minute", withTime, f),
                "Second" => DatePart("second", withTime, f),
                "Millisecond" => DatePart("millisecond", withTime, f),
                "Microsecond" => DatePart("microsecond", withTime, f, " % 1000"),
                "Nanosecond" => DatePart("nanosecond", withTime, f, " % 1000"),
                "DayOfYear" => DatePart("dayofyear", instance, f),
                "DayOfWeek" => new SqlTemplateExpression("(DATEPART(weekday, {0}) + @@DATEFIRST - 1) % 7", [instance], typeof(DayOfWeek), f.TypeMappingSource.GetMapping(typeof(DayOfWeek))),
                "Date" when type == typeof(DateTime) || type == typeof(DateTimeOffset) => new SqlTemplateExpression(
                    "CONVERT(date, {0})",
                    [instance],
                    typeof(DateTime),
                    type == typeof(DateTime) && StoreTypeName.Parse(instance.TypeMapping!.StoreType).BaseName == "date" ? instance.TypeMapping : SqlServerDateTimeTypeMapping.DatePart),
                "UtcDateTime" when type == typeof(DateTimeOffset) => new SqlTemplateExpression("CONVERT(datetime2, {0} AT TIME ZONE 'UTC')", [instance], typeof(DateTime), f.TypeMappingSource.GetMapping(typeof(DateTime))),
                _ => null,
            };
        }

        return null;
    }

    private static SqlExpression DatePart(string part, SqlExpression instance, SqlExpressionFactory f, string suffix = "")
        => new SqlTemplateExpression("DATEPART(" + part + ", {0})" + suffix, [instance], typeof(int), f.TypeMappingSource.GetMapping(typeof(int)));

    private static readonly SqlServerDateTimeTypeMapping Milliseconds = new("datetime2(3)");

    /// <summary>
    /// <paramref name="instance"/> in a type that has <paramref name="part"/>, cast only when its own type does not:
    /// <c>DATEADD</c> and <c>DATEPART</c> reject time parts of a <c>date</c>, and <c>DATEADD</c> returns the type of its argument,
    /// which cuts seconds from a <c>smalldatetime</c> and milliseconds from a <c>datetime2(0)</c>, and rounds those of a
    /// <c>datetime</c> to 1/300 seconds (cast with the 3 digits it is read with).
    /// </summary>
    private static SqlExpression WithTime(SqlExpression instance, string part, SqlExpressionFactory f)
    {
        var type = Nullable.GetUnderlyingType(instance.Type) ?? instance.Type;
        var name = StoreTypeName.Parse(instance.TypeMapping!.StoreType);
        var hasPart = name.BaseName switch
        {
            "date" => type != typeof(DateTime) || part is "year" or "month" or "day",
            "smalldatetime" => part is not ("second" or "millisecond"),
            "datetime" => part != "millisecond",
            "datetime2" or "datetimeoffset" or "time" => part != "millisecond" || !(name.Size < 3),
            _ => true,
        };
        return hasPart ? instance : f.Convert(instance, instance.Type, name.BaseName == "datetime" ? Milliseconds : f.TypeMappingSource.GetMapping(type));
    }

    private static SqlExpression? TranslateDateAdd(SqlExpression instance, string name, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory f)
    {
        var part = name switch
        {
            "AddYears" => "year",
            "AddMonths" => "month",
            "AddDays" => "day",
            "AddHours" => "hour",
            "AddMinutes" => "minute",
            "AddSeconds" => "second",
            "AddMilliseconds" => "millisecond",
            _ => null,
        };
        if (part is null || arguments.Count != 1)
        {
            return null;
        }

        if (arguments[0] is SqlConstantExpression { Value: double outOfRange } && Math.Abs(outOfRange) > int.MaxValue)
        {
            // DATEADD takes an int.
            return null;
        }

        var amount = arguments[0] switch
        {
            { Type: var t } when t == typeof(int) => arguments[0],
            SqlConstantExpression { Value: double d } when d == Math.Floor(d) && Math.Abs(d) <= int.MaxValue => f.Constant((int)d, typeof(int)),
            _ => null,
        };
        instance = f.ApplyDefaultTypeMapping(instance);
        if (amount is not null)
        {
            instance = WithTime(instance, part, f);
            return new SqlTemplateExpression("DATEADD(" + part + ", {0}, {1})", [f.ApplyDefaultTypeMapping(amount), instance], instance.Type, instance.TypeMapping);
        }

        // DATEADD takes whole units (it truncates a fraction), while .NET keeps it (AddDays(1.4) adds 1 day 9.6 hours): add
        // the whole units, then the fraction in milliseconds (precision: 1 ms). Sub-millisecond parts of AddMilliseconds
        // are truncated.
        var value = f.ApplyDefaultTypeMapping(arguments[0]);
        var millisecondsPerUnit = part switch
        {
            "day" => "86400000",
            "hour" => "3600000",
            "minute" => "60000",
            "second" => "1000",
            _ => null,
        };
        var whole = "DATEADD(" + part + ", CAST({0} AS int), {1})";
        instance = WithTime(instance, millisecondsPerUnit is null ? part : "millisecond", f);
        return millisecondsPerUnit is null
            ? new SqlTemplateExpression(whole, [value, instance], instance.Type, instance.TypeMapping)
            : new SqlTemplateExpression(
                "DATEADD(millisecond, CAST(ROUND(({0} - ROUND({0}, 0, 1)) * " + millisecondsPerUnit + ", 0) AS int), " + whole + ")",
                [value, instance],
                instance.Type,
                instance.TypeMapping);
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
                        f.Equal(f.Function("LTRIM", [f.Function("RTRIM", [arguments[0]], typeof(string), arguments[0].TypeMapping)], typeof(string), arguments[0].TypeMapping), f.Constant(string.Empty, typeof(string), arguments[0].TypeMapping))),
                _ => null,
            };
        }

        // The type of the arguments and the result: never char(n), which pads its values.
        var mapping = SqlServerSqlExpressionFactory.VariableLength(instance.TypeMapping);
        switch (name)
        {
            case nameof(string.ToUpper) or nameof(string.ToUpperInvariant) when arguments.Count == 0:
                return f.Function("UPPER", [instance], typeof(string), mapping);
            case nameof(string.ToLower) or nameof(string.ToLowerInvariant) when arguments.Count == 0:
                return f.Function("LOWER", [instance], typeof(string), mapping);
            case nameof(string.Trim) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                // TRIM(chars FROM x) (SQL Server 2017); TrimStart/TrimEnd(char) would need SQL Server 2022's LTRIM/RTRIM(x, chars).
                return new SqlTemplateExpression("TRIM({0} FROM {1})", [f.ApplyTypeMapping(arguments[0], mapping)!, instance], typeof(string), mapping);
            case nameof(string.Trim) when arguments.Count == 0:
                return f.Function("LTRIM", [f.Function("RTRIM", [instance], typeof(string), mapping)], typeof(string), mapping);
            case nameof(string.TrimStart) when arguments.Count == 0:
                return f.Function("LTRIM", [instance], typeof(string), mapping);
            case nameof(string.TrimEnd) when arguments.Count == 0:
                return f.Function("RTRIM", [instance], typeof(string), mapping);
            case nameof(string.Substring) when arguments.Count == 1:
                // Up to the end: DATALENGTH (bytes) is at least the number of characters, while LEN ignores trailing blanks.
                return f.Function("SUBSTRING", [instance, PlusOne(arguments[0], f), f.Function("DATALENGTH", [instance], typeof(int))], typeof(string), mapping);
            case nameof(string.Substring) when arguments.Count == 2:
                return f.Function("SUBSTRING", [instance, PlusOne(arguments[0], f), arguments[1]], typeof(string), mapping);
            case nameof(string.Replace) when arguments.Count == 2 && arguments[0].Type == typeof(string):
                return f.Function("REPLACE", [instance, f.ApplyTypeMapping(arguments[0], mapping)!, f.ApplyTypeMapping(arguments[1], mapping)!], typeof(string), mapping);
            case nameof(string.IndexOf) when arguments.Count == 1 && arguments[0].Type == typeof(string):
            {
                if (arguments[0] is SqlConstantExpression { Value: "" })
                {
                    return instance is ColumnExpression { IsNullable: false }
                        ? f.Constant(0, typeof(int))
                        : f.Case([new CaseWhenClause(f.IsNotNull(instance), f.Constant(0, typeof(int)))], null);
                }

                var value = f.ApplyTypeMapping(arguments[0], mapping)!;
                SqlExpression charIndex = f.Function("CHARINDEX", [value, instance], typeof(int));
                if (mapping is not { Size: > 0 })
                {
                    // CHARINDEX returns bigint when searching varchar(max)/nvarchar(max) (as EF Core, cast back to int).
                    charIndex = f.Convert(charIndex, typeof(int));
                }

                var index = f.MakeBinary(SqlBinaryOperator.Subtract, charIndex, f.Constant(1, typeof(int)), typeof(int));
                if (arguments[0] is SqlConstantExpression)
                {
                    return index;
                }

                // IndexOf("") is 0, but CHARINDEX('', x) is 0 (not found). DATALENGTH, because '' = ' ' in T-SQL.
                var empty = f.Equal(f.Function("DATALENGTH", [value], typeof(int)), f.Constant(0, typeof(int)));
                return f.Case([new CaseWhenClause(f.AndAlso(f.IsNotNull(instance), empty), f.Constant(0, typeof(int)))], index);
            }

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
        // The functions return a float for a real and an int for a smallint, which cannot be read as the C# type.
        var result = TranslateMathFunction(name, arguments, returnType, f);
        return result is SqlFunctionExpression { TypeMapping: { } mapping } && (mapping.ProviderClrType == typeof(float) || mapping.ProviderClrType == typeof(short))
            ? f.Convert(result, returnType, mapping)
            : result;
    }

    private static SqlExpression? TranslateMathFunction(string name, IReadOnlyList<SqlExpression> arguments, Type returnType, SqlExpressionFactory f)
    {
        var first = arguments.Count > 0 ? f.ApplyDefaultTypeMapping(arguments[0]) : null;
        switch (name)
        {
            case nameof(Math.Abs) when arguments.Count == 1:
                return f.Function("ABS", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Floor) when arguments.Count == 1:
                return f.Function("FLOOR", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Ceiling) when arguments.Count == 1:
                return f.Function("CEILING", [first!], returnType, first!.TypeMapping);
            case nameof(Math.Round) when arguments.Count == 1:
                return f.RoundToWhole(first!);
            case nameof(Math.Round) when arguments.Count == 2 && arguments[1].Type == typeof(int):
                return f.Function("ROUND", [SqlServerSqlExpressionFactory.Widen(first!), arguments[1]], returnType, first!.TypeMapping);
            case nameof(Math.Truncate) when arguments.Count == 1:
                return f.Function("ROUND", [first!, f.Constant(0, typeof(int)), f.Constant(1, typeof(int))], returnType, first!.TypeMapping);
            case nameof(Math.Max) or nameof(Math.Min) when arguments.Count == 2:
            {
                // SQL Server 2019 has no GREATEST/LEAST.
                var (a, b) = (arguments[0], arguments[1]);
                var mapping = a.TypeMapping ?? b.TypeMapping;
                var test = name == nameof(Math.Max) ? f.GreaterThanOrEqual(a, b) : f.LessThanOrEqual(a, b);
                return f.Case([new CaseWhenClause(test, f.ApplyTypeMapping(a, mapping)!)], f.ApplyTypeMapping(b, mapping));
            }

            case nameof(Math.Sqrt) when arguments.Count == 1:
                return f.Function("SQRT", [first!], returnType);
            case nameof(Math.Pow) when arguments.Count == 2:
                return f.Function("POWER", [first!, arguments[1]], returnType);
            case nameof(Math.Sign) when arguments.Count == 1:
                return f.Convert(f.Function("SIGN", [first!], first!.Type, first.TypeMapping), typeof(int));
            default:
                return null;
        }
    }

    internal static Type? ConvertTarget(string name)
        => name switch
        {
            nameof(Convert.ToInt32) => typeof(int),
            nameof(Convert.ToInt64) => typeof(long),
            nameof(Convert.ToInt16) => typeof(short),
            nameof(Convert.ToDecimal) => typeof(decimal),
            nameof(Convert.ToDouble) => typeof(double),
            nameof(Convert.ToBoolean) => typeof(bool),
            nameof(Convert.ToString) => typeof(string),
            nameof(Convert.ToByte) => typeof(byte),
            _ => null,
        };
}
