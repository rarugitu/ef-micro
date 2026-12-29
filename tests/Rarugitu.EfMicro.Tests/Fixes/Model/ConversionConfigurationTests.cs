using Rarugitu.EfMicro.Metadata;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>Conversions of keys and their foreign keys, opting out of a model-wide conversion, and the built-in converters.</summary>
public class ConversionConfigurationTests
{
    [Fact]
    public void A_property_can_opt_out_of_a_model_wide_conversion()
    {
        var model = BuildModel(
            b =>
            {
                b.Entity<MfConvFlags>().Property(f => f.Null).HasConversion((ValueConverter?)null);
                b.Entity<MfConvFlags>().Property(f => f.SameType).HasConversion<bool>();
            },
            c => c.Properties<bool>().HaveConversion<string>());

        Assert.Equal(typeof(string), Property<MfConvFlags>(model, "ModelWide").TypeMapping.ProviderClrType);
        Assert.Null(Property<MfConvFlags>(model, "Null").TypeMapping.Converter);
        Assert.Null(Property<MfConvFlags>(model, "SameType").TypeMapping.Converter);
    }

    public static TheoryData<ValueConverter> NumberConverters =>
    [
        .. Numbers<byte>(), .. Numbers<sbyte>(), .. Numbers<short>(), .. Numbers<ushort>(), .. Numbers<int>(), .. Numbers<uint>(),
        .. Numbers<long>(), .. Numbers<ulong>(), .. Numbers<float>(), .. Numbers<double>(), .. Numbers<decimal>(),
        new CastingConverter<MfConvColor, string>(),
    ];

    private static ValueConverter[] Numbers<TNumber>()
        where TNumber : struct
        =>
        [
            new EnumToNumberConverter<MfConvColor, TNumber>(),
            new EnumToNumberConverter<MfConvByteColor, TNumber>(),
            new CastingConverter<MfConvColor, TNumber>(),
            new CastingConverter<int, TNumber>(),
            new CastingConverter<decimal, TNumber>(),
            new BoolToZeroOneConverter<TNumber>(),
        ];

    private static IProperty Property<TEntity>(IModel model, string name) => model.GetEntityType(typeof(TEntity)).FindProperty(name)!;
}

public enum MfConvColor
{
    Red,
    Blue,
}

public enum MfConvByteColor : byte
{
    Red,
    Blue,
}

public class MfConvKind
{
    public MfConvColor Id { get; set; }
}

public class MfConvPart
{
    public MfConvColor Id { get; set; }
}

public class MfConvDetail
{
    public int Id { get; set; }

    public MfConvColor? PartId { get; set; }
}

public class MfConvFlags
{
    public int Id { get; set; }

    public bool ModelWide { get; set; }

    public bool Null { get; set; }

    public bool SameType { get; set; }
}

public class MfConvDocument
{
    public Guid Id { get; set; }
}

public class MfConvTagged
{
    public int Id { get; set; }

    public int? Tag { get; set; }
}
