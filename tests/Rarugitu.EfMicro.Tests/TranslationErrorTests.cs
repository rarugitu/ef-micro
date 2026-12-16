namespace Rarugitu.EfMicro.Tests;

/// <summary>Untranslatable and not-yet-implemented queries fail loudly (QRY-8; no silent client evaluation).</summary>
public class TranslationErrorTests
{
    private readonly ShopContext _db = Contexts.Npgsql();

    [Fact]
    public void Untranslatable_method_names_the_expression_and_suggests_a_fix()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _db.Products.Where(p => Describe(p.Name) == "x").ToQueryString());

        Assert.Contains("could not be translated to SQL", error.Message);
        Assert.Contains("Describe", error.Message);
    }

    [Fact]
    public void Navigations_in_queries_are_not_implemented_yet()
    {
        var error = Assert.Throws<NotImplementedException>(() => _db.Customers.Where(c => c.Orders.Count > 1).ToQueryString());

        Assert.Equal("EF Micro: navigations in queries ('Customer.Orders') not implemented yet (REL-2).", error.Message);
    }

    [Fact]
    public void Not_yet_implemented_operators_say_so()
    {
        var error = Assert.Throws<NotImplementedException>(() => _db.Products.Select(p => p.Name).ToQueryString());

        Assert.Equal("EF Micro: the LINQ operator 'Select' in this form not implemented yet (QRY-2).", error.Message);
    }

    [Fact]
    public void Include_is_not_implemented_yet()
    {
        var error = Assert.Throws<NotImplementedException>(() => _db.Customers.Include(c => c.Orders).ToQueryString());

        Assert.Contains("(REL-3)", error.Message);
    }

    [Fact]
    public async Task Writes_beyond_insert_are_not_implemented_yet()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.Contains("(WRT-3)", (await Assert.ThrowsAsync<NotImplementedException>(() => _db.Products.UpdateAsync(new Product(), ct))).Message);
        Assert.Contains("(WRT-4)", (await Assert.ThrowsAsync<NotImplementedException>(() => _db.Products.DeleteAsync(new Product(), ct))).Message);
        Assert.Contains("(WRT-2)", (await Assert.ThrowsAsync<NotImplementedException>(() => _db.Products.InsertRangeAsync([], ct))).Message);
    }

    [Fact]
    public async Task Keyless_types_cannot_be_inserted()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _db.Set<SalesSummary>().InsertAsync(new SalesSummary(), TestContext.Current.CancellationToken));

        Assert.Contains("keyless", error.Message);
    }

    private static string Describe(string value) => value.ToUpperInvariant();
}
