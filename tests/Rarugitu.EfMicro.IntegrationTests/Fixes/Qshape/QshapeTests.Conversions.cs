using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// The database compares and combines stored values, so both sides must be stored by the same conversion: 250 hundredths
// are not 250, and the text "Mid" is not the number 1.
public abstract partial class QshapeTests
{
    private const string DifferentConversions = "stored through different value conversions";

    public static TheoryData<string> DifferentlyStoredConditions => [.. DifferentlyStored.Keys];

    private static readonly Dictionary<string, Expression<Func<QsStored, bool>>> DifferentlyStored = new()
    {
        ["scale =="] = s => s.Cents == s.Mills,
        ["scale !="] = s => s.Cents != s.Mills,
        ["scale and plain"] = s => s.Cents == s.Plain,
        ["plain and scale"] = s => s.Plain >= s.Cents,
        ["scale <"] = s => s.Cents < s.Mills,
        ["scale +"] = s => s.Cents + s.Plain > 1,
        ["enum text and number"] = s => s.Text == s.Number,
        ["enum text and text"] = s => s.Text == s.Lower,
        ["enum nullable"] = s => s.OptNumber == s.Text,
        ["enum Equals"] = s => s.Text.Equals(s.Lower),
        ["number text and number"] = s => s.IntText == s.Int,
        ["??"] = s => (s.OptNumber ?? s.Text) == QsKind.Mid,
        ["?:"] = s => (s.Flag ? s.Cents : s.Plain) > 2,
        ["members"] = s => new { V = s.Cents } == new { V = s.Mills },
    };

    [Theory]
    [MemberData(nameof(DifferentlyStoredConditions))]
    public Task Comparing_values_of_different_conversions_is_a_translation_error(string condition)
        => AssertUntranslatableAsync(r => r.Stored.Where(DifferentlyStored[condition]).Select(s => s.Id), DifferentConversions);

    [Fact]
    public async Task Combining_queries_of_different_conversions_is_a_translation_error()
    {
        await AssertUntranslatableAsync(r => r.Stored.Select(s => s.Cents).Concat(r.Stored.Select(s => s.Plain)), DifferentConversions);
        await AssertUntranslatableAsync(r => r.Stored.Select(s => new { s.Id, V = s.Text }).Union(r.Stored.Select(s => new { s.Id, V = s.Lower })), DifferentConversions);
        await AssertUntranslatableAsync(r => r.Stored.Select(s => s.Flag).Except(r.Stored.Select(s => s.Inverted)), DifferentConversions);
        await AssertUntranslatableAsync(r => r.Stored.Join(r.Stored, a => a.Cents, b => b.Mills, (a, b) => new { a.Id, B = b.Id }), DifferentConversions);
        await AssertUntranslatableAsync(r => r.Stored.Join(r.Stored, a => new { a.Bit }, b => new { Bit = b.Inverted }, (a, b) => new { a.Id, B = b.Id }), DifferentConversions);
        await AssertUntranslatableAsync(r => r.Stored.Where(s => r.Stored.Select(x => x.Mills).Contains(s.Cents)).Select(s => s.Id), DifferentConversions);
        await AssertUntranslatableAsync(r => r.Stored.Where(s => r.Stored.Select(x => x.Cents).Contains(s.Plain)).Select(s => s.Id), DifferentConversions);
    }

    [Fact]
    public async Task Values_of_equal_conversions_are_compared()
    {
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Cents == s.Cents2).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Cents < s.Cents2).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Text == s.Text2).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Number != s.Wide).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.OptNumber == s.Wide).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Int < s.Long).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.OptInt == s.Int).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Long == s.OptInt).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => (int)s.Number == s.Int).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Short == s.Name).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Join(r.Stored, a => a.Cents, b => b.Cents2, (a, b) => new { a.Id, B = b.Id }));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => r.Stored.Select(x => x.Cents2).Contains(s.Cents)).Select(s => s.Id));

        // Booleans are compared as conditions, whatever they are stored as.
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Flag == s.Inverted).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Bit != s.Inverted).Select(s => s.Id));
    }

    [Fact]
    public async Task Values_of_equal_conversions_are_combined()
    {
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.Cents }).Concat(r.Stored.Select(s => new { s.Id, V = s.Cents2 })));
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => s.Text).Intersect(r.Stored.Where(s => s.Id < 3).Select(s => s.Text2)));

        // Enums stored in numbers of different sizes, in both orders.
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.Number }).Concat(r.Stored.Select(s => new { s.Id, V = s.Wide })));
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.Wide }).Union(r.Stored.Select(s => new { s.Id, V = s.Number })));
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.OptNumber ?? s.Wide }));
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.Flag ? s.Number : s.Wide }));
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.Short }).Union(r.Stored.Select(s => new { s.Id, V = s.Name })));
    }

    [Fact]
    public async Task Converted_values_are_compared_with_constants_and_parameters()
    {
        var cents = 2.5m;
        var kind = QsKind.Mid;
        QsKind[] kinds = [QsKind.Low, QsKind.Mid];
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Cents == cents || s.Mills == 7.5m).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => s.Text == kind || s.Lower == QsKind.High).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => kinds.Contains(s.Lower) && s.IntText == 1).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Select(s => new { s.Id, V = s.Flag ? s.Cents : 1.5m, W = s.OptNumber ?? kind }));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => r.Stored.Select(x => x.Cents).Contains(cents)).Select(s => s.Id));
    }

    [Fact]
    public async Task Contains_compares_booleans_of_different_conversions_as_conditions()
    {
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => r.Stored.Where(x => x.Id == 3).Select(x => x.Inverted).Contains(s.Flag)).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => r.Stored.Where(x => x.Id == 3).Select(x => x.Flag).Contains(s.Inverted)).Select(s => s.Id));
        await AssertSameAsLinqAsync(r => r.Stored.Where(s => r.Stored.Where(x => x.Id == s.Id).Select(x => x.Inverted).Contains(true)).Select(s => s.Id));
    }

    public static TheoryData<string> DifferentlyStoredSetters => [.. SettersOfDifferentConversions.Keys];

    private static readonly Dictionary<string, Action<UpdateSettersBuilder<QsStored>>> SettersOfDifferentConversions = new()
    {
        ["scale"] = s => s.SetProperty(x => x.Mills, x => x.Cents),
        ["scale from plain"] = s => s.SetProperty(x => x.Cents, x => x.Plain),
        ["plain from scale"] = s => s.SetProperty(x => x.Plain, x => x.Cents),
        ["computed"] = s => s.SetProperty(x => x.Cents, x => x.Plain + 1),
        ["enum text"] = s => s.SetProperty(x => x.Lower, x => x.Text),
        ["boolean"] = s => s.SetProperty(x => x.Inverted, x => x.Bit),
    };

    [Theory]
    [MemberData(nameof(DifferentlyStoredSetters))]
    public async Task Setting_a_property_to_a_value_of_another_conversion_is_a_translation_error(string setter)
    {
        await using var db = Fixture.Create();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.QsStored.ExecuteUpdateAsync(SettersOfDifferentConversions[setter], Ct));

        Assert.Contains("the value has a different value conversion than the property", error.Message);
    }

    [Fact]
    public async Task Setting_a_property_to_a_value_of_an_equal_conversion_stores_the_value()
    {
        await using var db = Fixture.Create();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
        var cents = 7.25m;

        await db.QsStored.Where(s => s.Id < 3).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.Cents, x => x.Cents2).SetProperty(x => x.Mills, x => x.Id == 1 ? cents : 1.5m).SetProperty(x => x.Text2, x => x.Text)
                .SetProperty(x => x.Lower, x => x.Flag ? QsKind.High : QsKind.Mid).SetProperty(x => x.Wide, x => x.OptNumber ?? QsKind.Mid)
                .SetProperty(x => x.OptNumber, x => x.Wide).SetProperty(x => x.Inverted, x => x.Flag).SetProperty(x => x.Bit, x => x.Int > 1)
                .SetProperty(x => x.Long, x => x.Int),
            Ct);

        AssertSameRows(
            QsShapes.Stored.Where(s => s.Id < 3).Select(x => new
            {
                Cents = x.Cents2, Mills = x.Id == 1 ? cents : 1.5m, Text2 = x.Text, Lower = x.Flag ? QsKind.High : QsKind.Mid, Wide = x.OptNumber ?? QsKind.Mid,
                OptNumber = (QsKind?)x.Wide, Inverted = x.Flag, Bit = x.Int > 1, Long = (long)x.Int,
            }),
            await db.QsStored.Where(s => s.Id < 3).Select(x => new { x.Cents, x.Mills, x.Text2, x.Lower, x.Wide, x.OptNumber, x.Inverted, x.Bit, x.Long }).ToListAsync(Ct));
    }
}
