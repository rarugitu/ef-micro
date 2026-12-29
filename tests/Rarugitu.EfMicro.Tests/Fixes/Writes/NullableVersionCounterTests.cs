using System.ComponentModel.DataAnnotations;
using Rarugitu.EfMicro.Tests.Fixes.Model;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

public class WritesUnitNullableVersioned
{
    public int Id { get; set; }

    [ConcurrencyCheck]
    public int? Version { get; set; }
}

public class WritesUnitRequiredVersioned
{
    public int Id { get; set; }

    [ConcurrencyCheck, Required]
    public long? Version { get; set; }
}

public sealed class WritesUnitNullableVersionedContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitNullableVersioned> Versioned { get; set; } = null!;
}

public sealed class WritesUnitRequiredVersionedContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitRequiredVersioned> Versioned { get; set; } = null!;
}

/// <summary>CON-2: a version counter that can be NULL cannot count (NULL + 1 is NULL), so the model rejects it.</summary>
public sealed class NullableVersionCounterTests
{
    [Fact]
    public void A_version_counter_whose_column_can_be_null_is_a_model_error()
        => Assert.Contains(
            "The version counter 'WritesUnitNullableVersioned.Version' can be null",
            ModelFixHelpers.ModelError(o => new WritesUnitNullableVersionedContext(o)),
            StringComparison.Ordinal);

    [Fact]
    public void A_required_version_counter_with_a_nullable_type_is_accepted()
    {
        using var db = new WritesUnitRequiredVersionedContext(ModelFixHelpers.Options());

        Assert.NotNull(db.Model);
    }
}
