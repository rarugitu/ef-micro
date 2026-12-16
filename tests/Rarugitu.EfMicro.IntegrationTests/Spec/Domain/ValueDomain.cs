using System.ComponentModel.DataAnnotations.Schema;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

// Value objects and converters (VAL).

/// <summary>Strongly typed key, stored as int (VAL-5).</summary>
public readonly record struct PersonId(int Value);

public sealed class PersonIdConverter() : ValueConverter<PersonId, int>(id => id.Value, value => new PersonId(value));

/// <summary>A value object mapped to one column by a model-wide convention (VAL-3).</summary>
public readonly record struct Money(decimal Amount);

public sealed class MoneyConverter() : ValueConverter<Money, decimal>(m => m.Amount, d => new Money(d));

/// <summary>Mapped with HasConversion(to, from) lambdas (VAL-3).</summary>
public sealed record Email(string Value);

public enum Mood
{
    Happy,
    Sad,
    Neutral,
}

/// <summary>A struct complex type nested inside <see cref="PostalAddress"/> (VAL-1). [ComplexType] is class-only, so it is configured fluently.</summary>
public record struct GeoPoint(double Lat, double Lng);

/// <summary>Complex type with a nested complex type; columns HomeAddress_Street, ..., HomeAddress_Location_Lat (VAL-1).</summary>
[ComplexType]
public record PostalAddress(string Street, string City, string Country, GeoPoint Location);

/// <summary>Optional complex type (VAL-2).</summary>
[ComplexType]
public record OfficeDesk(string Building, int Floor);

public class Person
{
    public PersonId Id { get; set; }

    public required string Name { get; set; }

    public required PostalAddress HomeAddress { get; set; }

    public OfficeDesk? Office { get; set; }

    public Money Salary { get; set; }

    /// <summary>enum ↔ string (VAL-4).</summary>
    public Mood Mood { get; set; }

    /// <summary>Guid ↔ string (VAL-4).</summary>
    public Guid ExternalRef { get; set; }

    /// <summary>bool ↔ number (VAL-4).</summary>
    public bool IsVip { get; set; }

    public required Email Email { get; set; }

    /// <summary>Guid ↔ bytes (VAL-4).</summary>
    public Guid? LegacyKey { get; set; }

    public List<Pet> Pets { get; set; } = [];
}

public class Pet
{
    public int Id { get; set; }

    /// <summary>Strongly typed FK, discovered from the navigation name (Owner + Id).</summary>
    public PersonId OwnerId { get; set; }

    public Person? Owner { get; set; }

    public required string Name { get; set; }
}

public sealed class ValueDb(MicroContextOptions<ValueDb> options) : MicroContext(options)
{
    public MicroSet<Person> People { get; set; } = null!;

    public MicroSet<Pet> Pets { get; set; } = null!;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<PersonId>().HaveConversion<PersonIdConverter>();
        configurationBuilder.Properties<Money>().HaveConversion<MoneyConverter>().HavePrecision(18, 2);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Person>(person =>
        {
            person.Property(p => p.Id).ValueGeneratedOnAdd();
            person.Property(p => p.Mood).HasConversion<string>().HasMaxLength(20);
            person.Property(p => p.ExternalRef).HasConversion<string>().HasMaxLength(36);
            person.Property(p => p.IsVip).HasConversion<int>();
            person.Property(p => p.Email).HasConversion(e => e.Value, s => new Email(s));
            person.Property(p => p.LegacyKey).HasConversion<byte[]>();
            person.ComplexProperty(p => p.HomeAddress).ComplexProperty(a => a.Location);
        });

        // Pet.Owner -> Person.Pets is left to conventions: FK "OwnerId" is discovered from "<Navigation>Id" (MAP-1).
    }
}
