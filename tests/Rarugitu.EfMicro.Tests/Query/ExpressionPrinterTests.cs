using System.Linq.Expressions;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Query.Translation;

namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>
/// The NativeAOT-safe expression printer (QRY-8 messages, REL-5 warning). Under NativeAOT the BCL printer throws on
/// extension nodes; these tests pin that EF Micro never hands an extension node to it.
/// </summary>
public sealed class ExpressionPrinterTests
{
    /// <summary>An extension node whose BCL printing would fail (as it does under NativeAOT).</summary>
    private sealed class UnprintableExtension(Type type) : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;

        public override Type Type { get; } = type;

        public override string ToString() => throw new NullReferenceException("printed through the BCL printer");
    }

    private sealed class CountingToString
    {
        public int Calls { get; private set; }

        public override string ToString()
        {
            Calls++;
            return "value";
        }
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void Prints_query_roots_and_parameters_inside_standard_nodes()
    {
        var root = EntityQueryRootExpression.Create<Author>();
        var a = Expression.Parameter(typeof(Author), "a");
        var predicate = Expression.Lambda<Func<Author, bool>>(
            Expression.Equal(Expression.Property(a, nameof(Author.Name)), new QueryParameterExpression("__name_0", typeof(string))), a);
        var where = Expression.Call(typeof(Queryable), nameof(Queryable.Where), [typeof(Author)], root, Expression.Quote(predicate));

        Assert.Equal("MicroSet<Author>.Where(a => (a.Name == @__name_0))", ExpressionPrinter.Print(where));
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void Prints_bindings_and_sql_nodes_with_their_own_text()
    {
        var column = new ColumnExpression("Name", "a", typeof(string), null, isNullable: false);
        var binding = new ScalarBinding(column, typeof(string));
        var call = Expression.Call(binding, typeof(string).GetMethod(nameof(string.ToUpperInvariant), Type.EmptyTypes)!);

        Assert.Equal("a.Name.ToUpperInvariant()", ExpressionPrinter.Print(call));
        Assert.Equal("a.Name", ExpressionPrinter.Print(binding));
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void Never_prints_foreign_extension_nodes_through_their_ToString()
    {
        var node = new UnprintableExtension(typeof(int));

        Assert.Equal("[UnprintableExtension]", ExpressionPrinter.Print(node));
        Assert.Equal("([UnprintableExtension] + 1)", ExpressionPrinter.Print(Expression.Add(node, Expression.Constant(1))));
        Assert.Equal("[UnprintableExtension]", ExpressionPrinter.Print(new UnprintableExtension(typeof(void))));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public void Hides_values_that_could_be_user_data_in_logs()
    {
        var sql = new SqlExpressionFactory(PostgreSql.Storage.NpgsqlTypeMappingSource.Instance);
        var text = new ScalarBinding(sql.Equal(sql.Constant("secret"), sql.Constant(5)), typeof(bool));
        var join = typeof(string).GetMethod(nameof(string.Join), [typeof(string), typeof(object[])])!;
        Expression Box(object value) => Expression.Convert(Expression.Constant(value), typeof(object));
        var call = Expression.Call(join, Expression.Constant("secret"), Expression.NewArrayInit(typeof(object), Box(1.5m), Box(true), Box(7), Expression.Convert(text, typeof(object))));

        Assert.Equal("Join('?', new [] {Convert('?', Object), Convert(True, Object), Convert(7, Object), Convert('?' = 5, Object)})", ExpressionPrinter.PrintForLog(call));
        Assert.Contains("secret", ExpressionPrinter.Print(call));
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void Shortens_long_expressions()
    {
        var text = ExpressionPrinter.Print(Expression.Constant(new string('x', 1_000)));

        Assert.Equal(403, text.Length);
        Assert.EndsWith("...", text);
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void Try_paths_do_not_format_error_messages()
    {
        var value = new CountingToString();
        var expression = Expression.Constant(value);

        using (TranslationErrors.Attempt())
        {
            _ = TranslationErrors.Untranslatable(expression, "reason.");
        }

        Assert.Equal(0, value.Calls);
        using var values = TranslationErrors.ShowValues(true);
        Assert.Contains("'value' could not be translated", TranslationErrors.Untranslatable(expression, "reason.").Message);
        Assert.Equal(1, value.Calls);
    }
}
