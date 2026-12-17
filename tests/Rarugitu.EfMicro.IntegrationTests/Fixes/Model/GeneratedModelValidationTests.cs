namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>Model validation on the generator path (generated constructors and accessors), no database needed.</summary>
public class GeneratedModelValidationTests
{
    private static string ModelError<TContext>(Func<MicroContextOptions<TContext>, TContext> create)
        where TContext : MicroContext
    {
        using var db = create(new MicroContextOptionsBuilder<TContext>().UseNpgsql("Host=unused").Options);
        return Assert.Throws<InvalidOperationException>(() => db.Model).Message;
    }

    [Fact]
    public void M11_int_parameter_for_an_int_nullable_property_is_a_model_error()
    {
        var message = ModelError<MfGeneratedRatingsDb>(o => new(o));

        Assert.Contains("No usable constructor was found for 'MfGeneratedRating'", message);
        Assert.Contains("'score' (Int32) for 'MfGeneratedRating.Score' (Int32?)", message);
    }
}

public class MfGeneratedRating(int id, int score)
{
    public int Id { get; } = id;

    public int? Score { get; } = score;
}

public sealed class MfGeneratedRatingsDb(MicroContextOptions<MfGeneratedRatingsDb> options) : MicroContext(options)
{
    public MicroSet<MfGeneratedRating> Ratings { get; set; } = null!;
}
