// These models are deliberately invalid: the tests assert that runtime validation rejects them.
#pragma warning disable EFM1001, EFM1002, EFM1003

using System.ComponentModel.DataAnnotations;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

// Models that must be rejected by validation on first use (MAP-11, CON-4). They never reach the database.

public class KeylessOrphan
{
    public string Label { get; set; } = "";

    public int Count { get; set; }
}

public sealed class MissingKeyDb(MicroContextOptions<MissingKeyDb> options) : MicroContext(options)
{
    public MicroSet<KeylessOrphan> Orphans { get; set; } = null!;
}

public class Body
{
    public int Id { get; set; }

    public List<Hand> Hands { get; set; } = [];
}

/// <summary>A navigation without an FK property: shadow FKs are not supported (REL-1, MAP-11).</summary>
public class Hand
{
    public int Id { get; set; }

    public Body Body { get; set; } = null!;
}

public sealed class MissingFkDb(MicroContextOptions<MissingFkDb> options) : MicroContext(options)
{
    public MicroSet<Hand> Hands { get; set; } = null!;

    public MicroSet<Body> Bodies { get; set; } = null!;
}

/// <summary>[ConcurrencyCheck] on a business column needs tracked original values: rejected (CON-4).</summary>
public class BusinessTokenEntity
{
    public int Id { get; set; }

    [ConcurrencyCheck]
    public string Name { get; set; } = "";
}

public sealed class BusinessTokenDb(MicroContextOptions<BusinessTokenDb> options) : MicroContext(options)
{
    public MicroSet<BusinessTokenEntity> Items { get; set; } = null!;
}

public class FluentTokenEntity
{
    public int Id { get; set; }

    public decimal Price { get; set; }
}

/// <summary>IsConcurrencyToken() on a decimal business column: rejected (CON-4).</summary>
public sealed class FluentTokenDb(MicroContextOptions<FluentTokenDb> options) : MicroContext(options)
{
    public MicroSet<FluentTokenEntity> Items { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<FluentTokenEntity>().Property(e => e.Price).IsConcurrencyToken();
}

/// <summary>Version counters (int/long with [ConcurrencyCheck]) are the supported application-managed tokens (CON-2).</summary>
public class LongCounterEntity
{
    public int Id { get; set; }

    [ConcurrencyCheck]
    public long Revision { get; set; }
}

public sealed class LongCounterDb(MicroContextOptions<LongCounterDb> options) : MicroContext(options)
{
    public MicroSet<LongCounterEntity> Items { get; set; } = null!;
}

public class UnmappableEntity
{
    public int Id { get; set; }

    /// <summary>No provider type mapping exists for a Stream.</summary>
    public Stream Payload { get; set; } = Stream.Null;
}

public sealed class UnmappedTypeDb(MicroContextOptions<UnmappedTypeDb> options) : MicroContext(options)
{
    public MicroSet<UnmappableEntity> Items { get; set; } = null!;
}

/// <summary>Two independent problems in one model: both must be reported (MAP-11).</summary>
public sealed class MultiErrorDb(MicroContextOptions<MultiErrorDb> options) : MicroContext(options)
{
    public MicroSet<KeylessOrphan> Orphans { get; set; } = null!;

    public MicroSet<BusinessTokenEntity> Items { get; set; } = null!;
}
