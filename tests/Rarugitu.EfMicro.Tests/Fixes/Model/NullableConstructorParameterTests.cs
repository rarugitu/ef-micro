using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>M-11: a non-nullable value-type constructor parameter cannot be bound to a nullable property.</summary>
public class NullableConstructorParameterTests
{
    [Fact]
    public void Int_parameter_for_an_int_nullable_property_is_a_model_error()
    {
        var message = ModelError(o => new MfRatingsDb(o));

        Assert.Contains("No usable constructor was found for 'MfRating'", message);
        Assert.Contains("'score' (Int32) for 'MfRating.Score' (Int32?)", message);
        Assert.Contains("Make the parameter nullable", message);
    }

    [Fact]
    public void Another_usable_constructor_is_chosen_without_an_error()
    {
        using var db = new MfRatingsWithDefaultDb(Options());

        Assert.Empty(db.Entity<MfRatingWithDefault>().ConstructorBinding.Parameters);
    }

    [Fact]
    public void Nullable_parameter_binds_to_a_nullable_property()
    {
        using var db = new MfNullableRatingsDb(Options());

        Assert.Equal(2, db.Entity<MfNullableRating>().ConstructorBinding.Parameters.Count);
    }
}

public class MfRating(int id, int score)
{
    public int Id { get; } = id;

    public int? Score { get; } = score;
}

public class MfRatingWithDefault
{
    public MfRatingWithDefault()
    {
    }

    public MfRatingWithDefault(int id, int score)
    {
        Id = id;
        Score = score;
    }

    public int Id { get; set; }

    public int? Score { get; set; }
}

public class MfNullableRating(int id, int? score)
{
    public int Id { get; } = id;

    public int? Score { get; } = score;
}

public sealed class MfRatingsDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfRating> Ratings { get; set; } = null!;
}

public sealed class MfRatingsWithDefaultDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfRatingWithDefault> Ratings { get; set; } = null!;
}

public sealed class MfNullableRatingsDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfNullableRating> Ratings { get; set; } = null!;
}
