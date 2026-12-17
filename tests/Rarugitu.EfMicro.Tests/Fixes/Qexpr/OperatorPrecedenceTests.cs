namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-4: parentheses of binary operands follow each dialect's operator precedence.</summary>
public sealed class OperatorPrecedenceTests
{
    [Theory]
    [InlineData("PostgreSql", "\"q\".\"I\" * (\"q\".\"J\" / \"q\".\"K\")")]
    [InlineData("SqlServer", "[q].[I] * ([q].[J] / [q].[K])")]
    public void Right_operand_of_equal_precedence_keeps_its_parentheses(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => n.I * (n.J / n.K)).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Modulo_and_bitwise_right_operands_keep_their_parentheses(string provider)
    {
        using var db = QxuContext.Create(provider);

        var modulo = db.Nums.Select(n => n.I * (n.J % n.K)).ToQueryString();
        var bitwise = db.Nums.Select(n => n.I | (n.J & n.K)).ToQueryString();

        Assert.Contains(provider == "SqlServer" ? "[q].[I] * ([q].[J] % [q].[K])" : "\"q\".\"I\" * (\"q\".\"J\" % \"q\".\"K\")", modulo);
        Assert.Contains(provider == "SqlServer" ? "[q].[I] | ([q].[J] & [q].[K])" : "\"q\".\"I\" | (\"q\".\"J\" & \"q\".\"K\")", bitwise);
    }

    /// <summary>T-SQL gives <c>&amp;</c>, <c>|</c> and <c>^</c> the precedence of <c>+</c> and <c>-</c>.</summary>
    [Fact]
    public void SqlServer_parenthesizes_arithmetic_under_bitwise_operators()
    {
        using var db = QxuContext.SqlServer();

        Assert.Contains("[q].[I] & ([q].[J] + [q].[K])", db.Nums.Select(n => n.I & (n.J + n.K)).ToQueryString());
        Assert.Contains("([q].[I] & [q].[J]) + [q].[K]", db.Nums.Select(n => (n.I & n.J) + n.K).ToQueryString());
        Assert.Contains("([q].[I] + [q].[J]) & [q].[K]", db.Nums.Select(n => n.I + n.J & n.K).ToQueryString());
    }

    /// <summary>PostgreSQL gives prefix <c>~</c> the precedence of the other operators, below <c>+</c>.</summary>
    [Fact]
    public void PostgreSql_parenthesizes_bitwise_not_under_arithmetic()
    {
        using var db = QxuContext.Npgsql();

        Assert.Contains("(~\"q\".\"I\") + \"q\".\"J\"", db.Nums.Select(n => ~n.I + n.J).ToQueryString());
        Assert.Contains("~(\"q\".\"I\" + \"q\".\"J\")", db.Nums.Select(n => ~(n.I + n.J)).ToQueryString());
    }

    /// <summary>Q-5: PostgreSQL's <c>^</c> is exponentiation; integer XOR is <c>#</c>.</summary>
    [Theory]
    [InlineData("PostgreSql", "\"q\".\"I\" # 2 = 1")]
    [InlineData("SqlServer", "[q].[I] ^ 2 = 1")]
    public void Integer_exclusive_or_uses_the_dialect_operator(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Where(n => (n.I ^ 2) == 1).ToQueryString();

        Assert.Contains(expected, sql);
    }

    /// <summary>C#'s lifted <c>bool? ^ bool?</c> is null when an operand is null: SQL Server's CASE keeps the NULL.</summary>
    [Fact]
    public void Lifted_boolean_exclusive_or_keeps_null_as_a_value_on_SqlServer()
    {
        using var db = QxuContext.SqlServer();

        var sql = db.Nums.Select(n => new { X = n.P ^ n.Q }).ToQueryString();

        Assert.Contains("WHEN [q].[P] <> [q].[Q] THEN CAST(1 AS bit)\n    WHEN NOT ([q].[P] <> [q].[Q]) THEN CAST(0 AS bit)\nEND AS [X]", sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Same_associative_operator_drops_the_right_parentheses(string provider)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => n.I + (n.J + n.K)).ToQueryString();

        Assert.Contains(provider == "SqlServer" ? "[q].[I] + [q].[J] + [q].[K]" : "\"q\".\"I\" + \"q\".\"J\" + \"q\".\"K\"", sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Negating_a_negative_constant_does_not_start_a_comment(string provider)
    {
        using var db = QxuContext.Create(provider);
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(QxuNum), "n");
        var lambda = System.Linq.Expressions.Expression.Lambda<Func<QxuNum, int>>(
            System.Linq.Expressions.Expression.Negate(System.Linq.Expressions.Expression.Constant(-5)), parameter);

        var sql = db.Nums.Select(lambda).ToQueryString();

        Assert.DoesNotContain("--", sql);
    }

    /// <summary>
    /// Property-style check: random integer trees are rendered, parsed back with the dialect's real precedence and
    /// evaluated; the value must equal C#'s for every sample row.
    /// </summary>
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Random_integer_expression_trees_evaluate_like_CSharp(string provider)
    {
        using var db = QxuContext.Create(provider);
        var dialect = provider == "SqlServer" ? SqlDialect.SqlServer : SqlDialect.PostgreSql;
        var random = new Random(20261217);
        for (var i = 0; i < 400; i++)
        {
            var lambda = IntExpressionTrees.Generate(random, includeXor: true);
            var sql = db.Nums.Select(lambda).ToQueryString();
            foreach (var row in IntExpressionTrees.Rows)
            {
                var expected = IntExpressionTrees.Evaluate(lambda, row);
                int actual;
                try
                {
                    actual = SqlIntExpression.Evaluate(sql, dialect, row);
                }
                catch (Exception e) when (e is OverflowException or DivideByZeroException)
                {
                    Assert.Fail($"{lambda.Body} rendered as {sql} fails for {row}: {e.Message}");
                    return;
                }

                Assert.True(expected == actual, $"{lambda.Body} = {expected} for {row}, but the SQL computes {actual}:\n{sql}");
            }
        }
    }
}
