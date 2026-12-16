namespace Rarugitu.EfMicro.AotSample;

internal static class SampleSections
{
    /// <summary>The sections that run, in order. Database sections share the schema created by <see cref="SchemaSection"/>.</summary>
    public static IReadOnlyList<ISampleSection> All { get; } =
    [
        new ModelSection(),
        new ExpressionTreeSection(),
        new QueryStringSection(),
        new SchemaSection(),
        new InsertSection(),
        new QuerySection(),
        new ComplexTypeSection(),
        new ConverterSection(),
        new MemberAccessSection(),
        new KeylessViewSection(),
        new TransactionSection(),
    ];

    /// <summary>V1 features not implemented in the library yet; each becomes a section when it lands.</summary>
    public static IReadOnlyList<string> Pending { get; } =
    [
        "Include / ThenInclude and navigations in queries (REL-2..REL-5)",
        "Projections with Select (QRY-2, interpreted under AOT)",
        "InsertRangeAsync batching (WRT-2)",
        "UpdateAsync / DeleteAsync with concurrency tokens (WRT-3, WRT-4, CON-1..CON-3)",
        "ExecuteUpdateAsync / ExecuteDeleteAsync (WRT-5)",
        "Global query filters (FLT-1..FLT-6)",
        "Contains over local collections (QRY-9)",
    ];
}
