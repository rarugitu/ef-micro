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
    [Trait("Requirement", "QRY-8")]
    public void Client_evaluation_outside_the_final_projection_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _db.Products.OrderBy(p => Describe(p.Name)).ToQueryString());

        Assert.Contains("could not be translated to SQL", error.Message);
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void Client_evaluation_in_the_final_projection_must_be_allowed()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _db.Products.Select(p => Describe(p.Name)).ToQueryString());
        var sql = _db.Products.AllowClientEvaluation().Select(p => Describe(p.Name)).ToQueryString();

        Assert.Equal(
            "The LINQ expression 'Describe(p.product_name)' could not be translated to SQL by EF Micro: the method 'TranslationErrorTests.Describe' has no SQL translation. "
            + "It could only run on the client, for every row the query returns, and nothing allows that here. "
            + "Compute it from the loaded rows (ToListAsync(), then LINQ to Objects), or call AllowClientEvaluation() on the query or on the context's options.",
            error.Message);
        Assert.Equal("SELECT \"p\".\"product_name\"\nFROM \"Products\" AS \"p\"", sql);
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
