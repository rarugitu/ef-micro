namespace Rarugitu.EfMicro.AotSample;

internal static class SampleSections
{
    /// <summary>The sections that run, in order. Database sections share the schema created by <see cref="SchemaSection"/>.</summary>
    public static IReadOnlyList<ISampleSection> All { get; } =
    [
        new ModelSection(),
        new ExpressionTreeSection(),
        new QueryStringSection(),
        new ConstructedRecordSection(),
        new SchemaSection(),
        new InsertSection(),
        new QuerySection(),
        new ComplexTypeSection(),
        new ConverterSection(),
        new MemberAccessSection(),
        new KeylessViewSection(),
        new TransactionSection(),
        new InsertRangeSection(),
        new ProjectionSection(),
        new OperatorSection(),
        new GroupBySection(),
        new JoinSection(),
        new SetOperationSection(),
        new ValueTypeCollectionSection(),
        new ContainsSection(),
        new TranslationSection(),
        new AsyncTerminalSection(),
        new NavigationSection(),
        new IncludeSection(),
        new QueryFilterSection(),
        new UpdateDeleteSection(),
        new ConcurrencySection(),
        new BulkSection(),
        new NestedComplexTypeSection(),
        new AdvancedTransactionSection(),
        new DependencyInjectionSection(),
        new DiagnosticsSection(),
    ];

    /// <summary>V1 features not covered yet; each becomes a section when it lands. Empty: every V1 feature is exercised.</summary>
    public static IReadOnlyList<string> Pending { get; } = [];
}

/// <summary>
/// EF Micro library bugs that only show under NativeAOT. Sections keep the affected checks, wrapped in
/// <see cref="SampleRunner.KnownLibraryIssueAsync"/>: they must pass under JIT, and are reported as [known] under AOT.
/// None are open (AOT-1, expression printing, was fixed by EF Micro's own expression printer).
/// </summary>
internal static class KnownLibraryIssues;
