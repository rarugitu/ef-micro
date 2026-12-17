using System.ComponentModel.DataAnnotations.Schema;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>M-12: facet and name validation, optional complex types, identifier case, abstract types, enum names.</summary>
public class SmallModelIssueTests
{
    [Theory]
    [InlineData(1, "The maximum length of 'MfFacetRow.Text' is -5; it must be at least 1.")]
    [InlineData(2, "The precision of 'MfFacetRow.Amount' is 0; it must be at least 1.")]
    [InlineData(3, "The scale of 'MfFacetRow.Amount' is 60; it must be between 0 and the precision (50).")]
    [InlineData(4, "The scale of 'MfFacetRow.Amount' is -1; it must be between 0 and the precision (10).")]
    [InlineData(5, "The table or view name configured for 'MfFacetRow' is empty.")]
    [InlineData(6, "The schema configured for 'MfFacetRow' is empty.")]
    [InlineData(7, "The column name configured for 'MfFacetRow.Text' is empty.")]
    [InlineData(8, "The property 'MfFacetRow.Count' is configured as optional (IsRequired(false)), but its type 'Int32' cannot hold null (M-12). Declare it as 'Int32?'")]
    public void Invalid_facets_and_names_are_model_errors(int variant, string expected)
    {
        foreach (var postgres in new[] { true, false })
        {
            Assert.Contains(expected, ModelFixHelpers.ModelError(o => MfFacetDb.Create(o, variant), postgres), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Valid_facets_build()
    {
        using var db = MfFacetDb.Create(ModelFixHelpers.Options(postgres: true), 0);

        var property = db.Model.FindEntityType(typeof(MfFacetRow))!.FindProperty(nameof(MfFacetRow.Amount))!;

        Assert.Equal((10, 2), (property.Precision, property.Scale));
    }

    [Fact]
    public void Decimal_precision_is_limited_by_the_provider()
    {
        Assert.Contains("The precision of 'MfFacetRow.Amount' is 39; SQL Server decimal columns allow at most 38.", ModelFixHelpers.ModelError(o => MfFacetDb.Create(o, 9)), StringComparison.Ordinal);
        using var postgres = MfFacetDb.Create(ModelFixHelpers.Options(postgres: true), 9);
        Assert.Equal(39, postgres.Model.FindEntityType(typeof(MfFacetRow))!.FindProperty(nameof(MfFacetRow.Amount))!.Precision);
        Assert.Contains("PostgreSQL numeric columns allow at most 1000.", ModelFixHelpers.ModelError(o => MfFacetDb.Create(o, 10), postgres: true), StringComparison.Ordinal);
    }

    [Fact]
    public void Column_names_differing_only_in_case_are_two_columns_on_PostgreSQL_only()
    {
        using var postgres = new MfCaseColumnsDb(ModelFixHelpers.Options(postgres: true));
        var columns = postgres.Model.FindEntityType(typeof(MfCaseColumnsRow))!.ColumnProperties.Select(p => p.ColumnName);
        Assert.Equal(["Id", "id"], columns.Order(StringComparer.Ordinal));

        Assert.Contains("are both mapped to column 'id'", ModelFixHelpers.ModelError(o => new MfCaseColumnsDb(o)), StringComparison.Ordinal);
    }

    [Fact]
    public void An_optional_complex_type_needs_a_required_member()
    {
        var message = ModelFixHelpers.ModelError(o => new MfAllNullableComplexDb(o), postgres: true);

        Assert.Contains("The optional complex property 'MfOptionalHolder.Address' has only nullable members", message, StringComparison.Ordinal);

        using var valid = new MfOneRequiredComplexDb(ModelFixHelpers.Options(postgres: true));
        Assert.True(valid.Model.FindEntityType(typeof(MfOptionalHolder))!.ComplexProperties.Single().IsNullable);
    }

    [Fact]
    public void A_required_complex_type_may_have_only_nullable_members()
    {
        using var db = new MfRequiredComplexDb(ModelFixHelpers.Options(postgres: true));

        Assert.False(db.Model.FindEntityType(typeof(MfRequiredHolder))!.ComplexProperties.Single().IsNullable);
    }

    [Fact]
    public void An_abstract_entity_type_is_a_model_error()
    {
        var message = ModelFixHelpers.ModelError(o => new MfAbstractDb(o), postgres: true);

        Assert.Contains("The entity type 'MfAnimal' is abstract, so EF Micro cannot create its instances", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_abstract_complex_type_is_a_model_error()
    {
        var message = ModelFixHelpers.ModelError(o => new MfAbstractComplexDb(o), postgres: true);

        Assert.Contains("The complex type 'MfShapeHolder.Shape#MfShape' is abstract", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enum_names_are_read_exactly_then_ignoring_case()
    {
        var converter = new EnumToStringConverter<MfCasedEnum>();

        Assert.Equal(MfCasedEnum.Open, converter.ConvertFromProvider("Open"));
        Assert.Equal(MfCasedEnum.Open, converter.ConvertFromProvider("OPEN"));
        Assert.Equal(MfCasedEnum.open, converter.ConvertFromProvider("open"));
        Assert.Equal(MfCasedEnum.Closed, converter.ConvertFromProvider("closed"));
        Assert.Equal(MfCasedEnum.Closed, converter.ConvertFromProvider("2"));
        Assert.Throws<ArgumentException>(() => converter.ConvertFromProvider("Bogus"));
    }
}

public enum MfCasedEnum
{
    Open,
    open,
    Closed,
}

public class MfFacetRow
{
    public int Id { get; set; }

    public string? Text { get; set; }

    public decimal Amount { get; set; }

    public int Count { get; set; }
}

/// <summary>The model is cached per context type, so each variant is its own type.</summary>
public abstract class MfFacetDb(MicroContextOptions options, int variant) : MicroContext(options)
{
    public MicroSet<MfFacetRow> Rows { get; set; } = null!;

    public static MfFacetDb Create(MicroContextOptions options, int variant)
        => variant switch
        {
            0 => new MfFacetDb0(options),
            1 => new MfFacetDb1(options),
            2 => new MfFacetDb2(options),
            3 => new MfFacetDb3(options),
            4 => new MfFacetDb4(options),
            5 => new MfFacetDb5(options),
            6 => new MfFacetDb6(options),
            7 => new MfFacetDb7(options),
            8 => new MfFacetDb8(options),
            9 => new MfFacetDb9(options),
            _ => new MfFacetDb10(options),
        };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfFacetRow>(row =>
        {
            row.Property(r => r.Amount).HasPrecision(10, 2);
            switch (variant)
            {
                case 1: row.Property(r => r.Text).HasMaxLength(-5); break;
                case 2: row.Property(r => r.Amount).HasPrecision(0); break;
                case 3: row.Property(r => r.Amount).HasPrecision(50, 60); break;
                case 4: row.Property(r => r.Amount).HasPrecision(10, -1); break;
                case 5: row.ToTable(""); break;
                case 6: row.ToTable("mf_facets", " "); break;
                case 7: row.Property(r => r.Text).HasColumnName(""); break;
                case 8: row.Property(r => r.Count).IsRequired(false); break;
                case 9: row.Property(r => r.Amount).HasPrecision(39, 2); break;
                case 10: row.Property(r => r.Amount).HasPrecision(1001, 2); break;
            }
        });
}

public sealed class MfFacetDb0(MicroContextOptions options) : MfFacetDb(options, 0);

public sealed class MfFacetDb1(MicroContextOptions options) : MfFacetDb(options, 1);

public sealed class MfFacetDb2(MicroContextOptions options) : MfFacetDb(options, 2);

public sealed class MfFacetDb3(MicroContextOptions options) : MfFacetDb(options, 3);

public sealed class MfFacetDb4(MicroContextOptions options) : MfFacetDb(options, 4);

public sealed class MfFacetDb5(MicroContextOptions options) : MfFacetDb(options, 5);

public sealed class MfFacetDb6(MicroContextOptions options) : MfFacetDb(options, 6);

public sealed class MfFacetDb7(MicroContextOptions options) : MfFacetDb(options, 7);

public sealed class MfFacetDb8(MicroContextOptions options) : MfFacetDb(options, 8);

public sealed class MfFacetDb9(MicroContextOptions options) : MfFacetDb(options, 9);

public sealed class MfFacetDb10(MicroContextOptions options) : MfFacetDb(options, 10);

public class MfCaseColumnsRow
{
    public int Id { get; set; }

    public int Other { get; set; }
}

public sealed class MfCaseColumnsDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfCaseColumnsRow> Rows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfCaseColumnsRow>().Property(r => r.Other).HasColumnName("id");
}

public class MfOptionalAddress
{
    public string? City { get; set; }

    public string? Zip { get; set; }
}

public class MfOptionalAddressWithCountry
{
    public string Country { get; set; } = "";

    public string? City { get; set; }
}

public class MfOptionalHolder
{
    public int Id { get; set; }

    public MfOptionalAddress? Address { get; set; }

    public MfOptionalAddressWithCountry? Other { get; set; }
}

public sealed class MfAllNullableComplexDb(MicroContextOptions options) : MfOptionalComplexDb(options, allNullable: true);

public sealed class MfOneRequiredComplexDb(MicroContextOptions options) : MfOptionalComplexDb(options, allNullable: false);

public abstract class MfOptionalComplexDb(MicroContextOptions options, bool allNullable) : MicroContext(options)
{
    public MicroSet<MfOptionalHolder> Holders { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfOptionalHolder>(holder =>
        {
            if (allNullable)
            {
                holder.ComplexProperty(h => h.Address);
                holder.Ignore(h => h.Other);
            }
            else
            {
                holder.ComplexProperty(h => h.Other);
                holder.Ignore(h => h.Address);
            }
        });
}

public class MfRequiredHolder
{
    public int Id { get; set; }

    public MfOptionalAddress Address { get; set; } = new();
}

public sealed class MfRequiredComplexDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfRequiredHolder> Holders { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfRequiredHolder>().ComplexProperty(h => h.Address);
}

public abstract class MfAnimal
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class MfAbstractDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfAnimal> Animals { get; set; } = null!;
}

[ComplexType]
public abstract class MfShape
{
    public int Sides { get; set; }
}

public class MfShapeHolder
{
    public int Id { get; set; }

    public MfShape Shape { get; set; } = null!;
}

public sealed class MfAbstractComplexDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfShapeHolder> Holders { get; set; } = null!;
}
