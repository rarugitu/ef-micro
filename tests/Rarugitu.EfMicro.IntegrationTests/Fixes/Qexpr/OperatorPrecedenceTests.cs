using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Q-4 (and Q-5): operator precedence and integer operators, compared with C# over random expression trees.</summary>
public abstract class OperatorPrecedenceTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task Right_operands_of_equal_precedence_keep_their_meaning()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { A = n.I * (n.J / n.K), B = n.I * (n.J % n.K), C = n.I | (n.J & n.Id), D = n.I & (n.J + n.Id), E = ~n.I + n.J })
            .ToListAsync(Ct);

        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { A = n.I * (n.J / n.K), B = n.I * (n.J % n.K), C = n.I | (n.J & n.Id), D = n.I & (n.J + n.Id), E = ~n.I + n.J })
            .ToList();
        Assert.Equal(expected, actual);
    }

    /// <summary>Random integer trees (+ - * / % &amp; | ^ and unary - ~) give the same values as C# for every row.</summary>
    [Fact]
    public async Task Random_integer_expression_trees_match_CSharp()
    {
        await using var db = Db();
        var random = new Random(20261217);
        for (var batch = 0; batch < 25; batch++)
        {
            var trees = Enumerable.Range(0, 8).Select(_ => RandomTree(random)).ToArray();
            var parameter = Expression.Parameter(typeof(QxNum), "n");
            var init = Expression.MemberInit(
                Expression.New(typeof(QxTreeResult)),
                trees.Select((t, i) => Expression.Bind(typeof(QxTreeResult).GetProperty("R" + i)!, Rebind(t, parameter))));
            var selector = Expression.Lambda<Func<QxNum, QxTreeResult>>(Expression.MemberInit(
                Expression.New(typeof(QxTreeResult)),
                [Expression.Bind(typeof(QxTreeResult).GetProperty(nameof(QxTreeResult.Id))!, Expression.Property(parameter, nameof(QxNum.Id))), .. init.Bindings]), parameter);

            var actual = await db.Nums.OrderBy(n => n.Id).Select(selector).ToListAsync(Ct);
            var expected = QexprSeed.Nums.OrderBy(n => n.Id).Select(selector.Compile()).ToList();
            for (var row = 0; row < expected.Count; row++)
            {
                for (var i = 0; i < trees.Length; i++)
                {
                    var e = expected[row].Get(i);
                    var a = actual[row].Get(i);
                    Assert.True(e == a, $"{trees[i].Body} = {e} in C# for row {expected[row].Id}, but {a} in SQL:\n{db.Nums.Select(trees[i]).ToQueryString()}");
                }
            }
        }
    }

    /// <summary>Q-5: <c>^</c> is integer XOR (<c>#</c> on PostgreSQL, where <c>^</c> is exponentiation); <c>bool ^ bool</c> still works.</summary>
    [Fact]
    public async Task Exclusive_or_is_bitwise_on_integers_and_inequality_on_booleans()
    {
        await using var db = Db();

        var where = await db.Nums.Where(n => (n.I ^ 2) == 1).Select(n => n.Id).ToListAsync(Ct);
        var projected = await db.Nums.OrderBy(n => n.Id).Select(n => new { X = n.I ^ n.J, B = n.Active ^ (n.Id > 2), N = n.P ^ n.Q }).ToListAsync(Ct);

        Assert.Equal(ExpectedNums.Where(n => (n.I ^ 2) == 1).Select(n => n.Id).ToList(), where);
        Assert.Equal(
            ExpectedNums.OrderBy(n => n.Id).Select(n => new { X = n.I ^ n.J, B = n.Active ^ (n.Id > 2), N = n.P ^ n.Q }).ToList(),
            projected);
    }

    private static Expression<Func<QxNum, int>> RandomTree(Random random) => QxIntTrees.Generate(random, includeXor: true);

    private static Expression Rebind(Expression<Func<QxNum, int>> lambda, ParameterExpression parameter)
        => new Replacer(lambda.Parameters[0], parameter).Visit(lambda.Body);

    private sealed class Replacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}

public sealed class QxTreeResult
{
    public int Id { get; set; }

    public int R0 { get; set; }

    public int R1 { get; set; }

    public int R2 { get; set; }

    public int R3 { get; set; }

    public int R4 { get; set; }

    public int R5 { get; set; }

    public int R6 { get; set; }

    public int R7 { get; set; }

    public int Get(int index) => index switch { 0 => R0, 1 => R1, 2 => R2, 3 => R3, 4 => R4, 5 => R5, 6 => R6, _ => R7 };
}

/// <summary>Random integer trees over <c>n.I</c>, <c>n.J</c>, <c>n.K</c> that never overflow or divide by zero on the seed rows.</summary>
internal static class QxIntTrees
{
    public static Expression<Func<QxNum, int>> Generate(Random random, bool includeXor, int maxDepth = 4)
    {
        var parameter = Expression.Parameter(typeof(QxNum), "n");
        while (true)
        {
            var body = Node(random, parameter, maxDepth, includeXor);
            if (body.ToString().Contains("n.", StringComparison.Ordinal) && QexprSeed.Nums.All(r => TryEvaluate(body, r)))
            {
                return Expression.Lambda<Func<QxNum, int>>(body, parameter);
            }
        }
    }

    private static Expression Node(Random random, ParameterExpression n, int depth, bool includeXor)
    {
        if (depth == 0 || random.Next(4) == 0)
        {
            return random.Next(3) == 0 ? Expression.Constant(random.Next(-9, 10)) : Expression.Property(n, "IJK"[random.Next(3)].ToString());
        }

        var choice = random.Next(includeXor ? 10 : 9);
        if (choice < 2)
        {
            var operand = Node(random, n, depth - 1, includeXor);
            return choice == 0 ? Expression.Negate(operand) : Expression.Not(operand);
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
            _ => Expression.ExclusiveOr(left, right),
        };
    }

    private static bool TryEvaluate(Expression node, QxNum row)
    {
        try
        {
            Eval(node);
            return true;
        }
        catch (Exception e) when (e is OverflowException or DivideByZeroException)
        {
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
                case UnaryExpression u:
                    return ~Eval(u.Operand);
                case BinaryExpression b:
                {
                    long l = Eval(b.Left);
                    long r = Eval(b.Right);
                    return checked((int)(b.NodeType switch
                    {
                        ExpressionType.Add => l + r,
                        ExpressionType.Subtract => l - r,
                        ExpressionType.Multiply => l * r,
                        ExpressionType.Divide => r == 0 ? throw new DivideByZeroException() : l / r,
                        ExpressionType.Modulo => r == 0 ? throw new DivideByZeroException() : l % r,
                        ExpressionType.And => l & r,
                        ExpressionType.Or => l | r,
                        _ => l ^ r,
                    }));
                }

                default:
                    throw new InvalidOperationException(e.ToString());
            }
        }
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class OperatorPrecedenceTests_PostgreSql(QexprPostgreSqlFixture fixture) : OperatorPrecedenceTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class OperatorPrecedenceTests_SqlServer(QexprSqlServerFixture fixture) : OperatorPrecedenceTests(fixture);
