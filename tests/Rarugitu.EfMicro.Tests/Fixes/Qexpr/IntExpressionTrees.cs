using System.Globalization;
using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>
/// Random integer expression trees over <c>n.I</c>, <c>n.J</c>, <c>n.K</c> and small constants (Q-4, Q-5). A tree is only
/// returned when it evaluates without overflow or division by zero for every sample row, so C# and SQL must agree.
/// </summary>
internal static class IntExpressionTrees
{
    public static readonly (int I, int J, int K)[] Rows = [(7, 3, -2), (-5, 2, 9), (12, -4, 5), (0, 6, -7), (1, 1, 1), (-9, -8, 3)];

    public static Expression<Func<QxuNum, int>> Generate(Random random, bool includeXor, int maxDepth = 4)
    {
        var parameter = Expression.Parameter(typeof(QxuNum), "n");
        while (true)
        {
            var body = Node(random, parameter, maxDepth, includeXor);
            // A tree without columns is evaluated on the client (a parameter): only trees over columns test the SQL.
            if (body.ToString().Contains("n.", StringComparison.Ordinal) && Rows.All(r => TryEvaluate(body, parameter, r, out _)))
            {
                return Expression.Lambda<Func<QxuNum, int>>(body, parameter);
            }
        }
    }

    public static int Evaluate(Expression<Func<QxuNum, int>> lambda, (int I, int J, int K) row)
        => lambda.Compile()(new QxuNum { I = row.I, J = row.J, K = row.K });

    private static Expression Node(Random random, ParameterExpression n, int depth, bool includeXor)
    {
        if (depth == 0 || random.Next(4) == 0)
        {
            return random.Next(3) switch
            {
                0 => Expression.Constant(random.Next(-9, 10)),
                _ => Expression.Property(n, "IJK"[random.Next(3)].ToString()),
            };
        }

        var choice = random.Next(includeXor ? 11 : 10);
        if (choice == 0)
        {
            return Expression.Negate(Node(random, n, depth - 1, includeXor));
        }

        if (choice == 1)
        {
            return Expression.Not(Node(random, n, depth - 1, includeXor));
        }

        var left = Node(random, n, depth - 1, includeXor);
        var right = Node(random, n, depth - 1, includeXor);
        return choice switch
        {
            2 => Expression.Add(left, right),
            3 => Expression.Subtract(left, right),
            4 => Expression.Multiply(left, right),
            5 => Expression.Divide(left, right),
            6 => Expression.Modulo(left, right),
            7 => Expression.And(left, right),
            8 => Expression.Or(left, right),
            9 => Expression.Add(left, Expression.Multiply(right, left)),
            _ => Expression.ExclusiveOr(left, right),
        };
    }

    private static bool TryEvaluate(Expression node, ParameterExpression n, (int I, int J, int K) row, out int value)
    {
        try
        {
            value = Eval(node);
            return true;
        }
        catch (Exception e) when (e is OverflowException or DivideByZeroException)
        {
            value = 0;
            return false;
        }

        int Eval(Expression e)
        {
            switch (e)
            {
                case ConstantExpression c:
                    return (int)c.Value!;
                case MemberExpression m:
                    return m.Member.Name switch { "I" => row.I, "J" => row.J, _ => row.K };
                case UnaryExpression { NodeType: ExpressionType.Negate } u:
                    return checked(-Eval(u.Operand));
                case UnaryExpression { NodeType: ExpressionType.Not } u:
                    return ~Eval(u.Operand);
                case BinaryExpression b:
                {
                    long l = Eval(b.Left);
                    long r = Eval(b.Right);
                    var result = b.NodeType switch
                    {
                        ExpressionType.Add => l + r,
                        ExpressionType.Subtract => l - r,
                        ExpressionType.Multiply => l * r,
                        ExpressionType.Divide => r == 0 ? throw new DivideByZeroException() : l / r,
                        ExpressionType.Modulo => r == 0 ? throw new DivideByZeroException() : l % r,
                        ExpressionType.And => l & r,
                        ExpressionType.Or => l | r,
                        _ => l ^ r,
                    };
                    return checked((int)result);
                }

                default:
                    throw new InvalidOperationException(e.ToString());
            }
        }
    }
}

/// <summary>The SQL dialects' operator precedence, used to parse and evaluate generated integer expressions.</summary>
internal enum SqlDialect
{
    /// <summary>
    /// PostgreSQL: unary minus binds tightest, then <c>* / %</c>, then <c>+ -</c>, then every other operator (<c>&amp;</c>,
    /// <c>|</c>, <c>#</c>, prefix <c>~</c>) at one level, all left-associative.
    /// </summary>
    PostgreSql,

    /// <summary>
    /// T-SQL: <c>~</c> binds tightest, then <c>* / %</c>, then unary and binary <c>+ -</c> together with <c>&amp; ^ |</c> at
    /// one level, left-associative.
    /// </summary>
    SqlServer,
}

/// <summary>
/// A small parser and evaluator for the integer SQL expressions EF Micro renders (Q-4): it applies the dialect's real
/// precedence, so a missing parenthesis changes the computed value.
/// </summary>
internal sealed class SqlIntExpression
{
    private readonly List<string> _tokens;
    private readonly SqlDialect _dialect;
    private readonly IReadOnlyDictionary<string, int> _parameters;
    private int _position;

    private SqlIntExpression(List<string> tokens, SqlDialect dialect, IReadOnlyDictionary<string, int> parameters)
    {
        _tokens = tokens;
        _dialect = dialect;
        _parameters = parameters;
    }

    /// <summary>Evaluates the projection of <paramref name="queryString"/> (a ToQueryString result) for one row.</summary>
    public static int Evaluate(string queryString, SqlDialect dialect, (int I, int J, int K) row)
    {
        var parameters = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = queryString.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        var selectLine = Array.FindIndex(lines, l => l.StartsWith("SELECT ", StringComparison.Ordinal));
        foreach (var line in lines.Take(selectLine))
        {
            // -- @p='5' (PostgreSQL) or DECLARE @p int = 5; (SQL Server)
            var at = line.IndexOf('@', StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            var nameEnd = at + 1;
            while (nameEnd < line.Length && (char.IsLetterOrDigit(line[nameEnd]) || line[nameEnd] == '_'))
            {
                nameEnd++;
            }

            var digits = new string(line[nameEnd..].Where(c => char.IsDigit(c) || c == '-').ToArray());
            parameters[line[at..nameEnd]] = int.Parse(digits, CultureInfo.InvariantCulture);
        }

        var projection = string.Join(" ", lines.Skip(selectLine).TakeWhile(l => !l.StartsWith("FROM ", StringComparison.Ordinal)))["SELECT ".Length..];
        var parser = new SqlIntExpression(Tokenize(projection), dialect, parameters);
        var value = parser.ParseExpression(0, row);
        if (parser._position != parser._tokens.Count)
        {
            throw new InvalidOperationException($"Unexpected '{parser._tokens[parser._position]}' in: {projection}");
        }

        return value;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                throw new InvalidOperationException($"'--' starts a comment in: {text}");
            }
            else if (char.IsDigit(c))
            {
                var start = i;
                while (i < text.Length && char.IsDigit(text[i]))
                {
                    i++;
                }

                tokens.Add(text[start..i]);
            }
            else if (c is '"' or '[')
            {
                // "n"."I" or [n].[I]: a column, named by its last part.
                var name = string.Empty;
                while (i < text.Length && text[i] is '"' or '[')
                {
                    var close = text.IndexOf(c == '"' ? '"' : ']', i + 1);
                    name = text[(i + 1)..close];
                    i = close + 1;
                    if (i < text.Length && text[i] == '.')
                    {
                        i++;
                    }
                }

                tokens.Add("$" + name);
            }
            else if (c == '@')
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                tokens.Add(text[start..i]);
            }
            else if (char.IsLetter(c))
            {
                var start = i;
                while (i < text.Length && char.IsLetterOrDigit(text[i]))
                {
                    i++;
                }

                tokens.Add(text[start..i].ToUpperInvariant());
            }
            else
            {
                tokens.Add(c.ToString());
                i++;
            }
        }

        return tokens;
    }

    private int? BinaryPrecedence(string token)
        => (_dialect, token) switch
        {
            (_, "*" or "/" or "%") => 70,
            (_, "+" or "-") => 60,
            (SqlDialect.PostgreSql, "&" or "|" or "#") => 50,
            (SqlDialect.SqlServer, "&" or "|" or "^") => 60,
            _ => null,
        };

    private int PrefixPrecedence(string token)
        => (_dialect, token) switch
        {
            (SqlDialect.PostgreSql, "-") => 80,
            (SqlDialect.PostgreSql, "~") => 50,
            (SqlDialect.SqlServer, "-") => 60,
            (SqlDialect.SqlServer, "~") => 90,
            _ => throw new InvalidOperationException($"Unexpected '{token}'."),
        };

    private int ParseExpression(int minPrecedence, (int I, int J, int K) row)
    {
        var left = ParsePrefix(row);
        while (_position < _tokens.Count && BinaryPrecedence(_tokens[_position]) is { } precedence && precedence >= minPrecedence)
        {
            var op = _tokens[_position++];
            var right = ParseExpression(precedence + 1, row);
            left = op switch
            {
                "+" => checked(left + right),
                "-" => checked(left - right),
                "*" => checked(left * right),
                "/" => checked(left / right),
                "%" => left % right,
                "&" => left & right,
                "|" => left | right,
                _ => left ^ right,
            };
        }

        return left;
    }

    private int ParsePrefix((int I, int J, int K) row)
    {
        var token = _tokens[_position++];
        switch (token)
        {
            case "(":
            {
                var value = ParseExpression(0, row);
                Expect(")");
                return value;
            }

            case "-" or "~":
            {
                var operand = ParseExpression(PrefixPrecedence(token) + 1, row);
                return token == "-" ? checked(-operand) : ~operand;
            }

            case "CAST":
            {
                Expect("(");
                var value = ParseExpression(0, row);
                Expect("AS");
                while (_tokens[_position] != ")")
                {
                    _position++;
                }

                Expect(")");
                return value;
            }

            case ['$', ..]:
                return token[1..] switch { "I" => row.I, "J" => row.J, "K" => row.K, var other => throw new InvalidOperationException($"Unknown column {other}.") };
            case ['@', ..]:
                return _parameters[token];
            default:
                return int.Parse(token, CultureInfo.InvariantCulture);
        }
    }

    private void Expect(string token)
    {
        if (_tokens[_position++] != token)
        {
            throw new InvalidOperationException($"Expected '{token}' at {_position - 1}.");
        }
    }
}
