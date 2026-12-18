namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>
/// QRY-8: who may run client code. In the collection that does not run in parallel, because the application's switch
/// applies to every context.
/// </summary>
[Collection(PlanCacheCollection.Name)]
public sealed class ClientEvaluationTests
{
    private const string Switch = "Rarugitu.EfMicro.AllowClientEvaluation";

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void The_options_of_the_context_win_over_the_switch_of_the_application()
    {
        var options = new MicroContextOptionsBuilder<LibraryContext>().UseNpgsql("Host=unused");
        Assert.False(options.Options.IsClientEvaluationAllowed);
        Assert.True(new MicroContextOptionsBuilder<LibraryContext>(options.Options).AllowClientEvaluation().Options.IsClientEvaluationAllowed);

        AppContext.SetSwitch(Switch, true);
        try
        {
            Assert.True(options.Options.IsClientEvaluationAllowed);
            Assert.False(new MicroContextOptionsBuilder<LibraryContext>(options.Options).AllowClientEvaluation(false).Options.IsClientEvaluationAllowed);
            using var db = LibraryContexts.Npgsql();
            Assert.StartsWith("SELECT", db.Authors.Select(a => Shout(a.Name)).ToQueryString(), StringComparison.Ordinal);
        }
        finally
        {
            AppContext.SetSwitch(Switch, false);
        }

        Assert.False(options.Options.IsClientEvaluationAllowed);
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void The_query_can_allow_it_anywhere()
    {
        using var db = LibraryContexts.Npgsql();
        var sql = db.Authors.AllowClientEvaluation().Where(a => a.Id > 1).Select(a => Shout(a.Name)).ToQueryString();

        Assert.Equal(sql, db.Authors.Where(a => a.Id > 1).AllowClientEvaluation().Select(a => Shout(a.Name)).ToQueryString());
        Assert.Equal(sql, db.Authors.Where(a => a.Id > 1).Select(a => Shout(a.Name)).AllowClientEvaluation().ToQueryString());
        Assert.Throws<InvalidOperationException>(() => db.Authors.Where(a => a.Id > 1).Select(a => Shout(a.Name)).ToQueryString());
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    [Trait("Requirement", "QRY-10")]
    public void A_cached_query_is_checked_each_time()
    {
        using var db = LibraryContexts.Npgsql();
        db.UseShapeCache();
        string Query(MicroContext context, int id) => ((LibraryContext)context).Authors.Where(a => a.Id == id).Select(a => Shout(a.Name)).ToQueryString();

        for (var id = 0; id < 3; id++)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Query(db, id));
            Assert.Contains("AllowClientEvaluation()", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public void The_error_names_every_place()
    {
        using var db = LibraryContexts.Npgsql();

        var error = Assert.Throws<InvalidOperationException>(() => db.Authors.Select(a => new { A = Shout(a.Name), B = Shout(a.Name), C = a.Name.PadLeft(a.Id) }).ToQueryString());

        Assert.Contains("the method 'ClientEvaluationTests.Shout' has no SQL translation", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("The same applies to 'a.Name.PadLeft(a.Id)'.", error.Message, StringComparison.Ordinal);
    }

    private static string Shout(string text) => text + "!";
}
