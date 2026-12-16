namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

/// <summary>Shared helpers of the query-structure fix tests; one subclass per provider.</summary>
public abstract partial class QshapeTests(QshapeFixture fixture)
{
    protected QshapeFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static IQueryable<QsCustomer> Customers => QshapeSeed.Customers.AsQueryable();

    protected static IQueryable<QsOrder> Orders => QshapeSeed.Orders.AsQueryable();

    protected static IQueryable<QsShipper> Shippers => QshapeSeed.Shippers.AsQueryable();

    /// <summary>Asserts the same elements in any order (elements are compared through their text, e.g. anonymous types).</summary>
    protected static void AssertSameRows<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        var e = expected.Select(x => Describe(x)).Order(StringComparer.Ordinal).ToList();
        var a = actual.Select(x => Describe(x)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(e, a);
    }

    /// <summary>Applies AsSplitQuery when <paramref name="split"/> is set.</summary>
    protected static IQueryable<T> Mode<T>(IQueryable<T> query, bool split)
        where T : class
        => split ? query.AsSplitQuery() : query;

    /// <summary>The text of a value, with the contents of nested collections (in any order: they are sorted).</summary>
    protected static string Describe(object? value)
        => value switch
        {
            null => "null",
            string s => s,
            decimal d => d.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            System.Collections.IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Describe).Order(StringComparer.Ordinal)) + "]",
            _ when value.GetType().Name.Contains("AnonymousType", StringComparison.Ordinal) =>
                "{ " + string.Join(", ", value.GetType().GetProperties().Select(p => p.Name + " = " + Describe(p.GetValue(value)))) + " }",
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        };
}

[Collection(PostgreSqlQshapeCollection.Name)]
public sealed class PostgreSqlQshapeTests(PostgreSqlQshapeFixture fixture) : QshapeTests(fixture);

[Collection(SqlServerQshapeCollection.Name)]
public sealed class SqlServerQshapeTests(SqlServerQshapeFixture fixture) : QshapeTests(fixture);
