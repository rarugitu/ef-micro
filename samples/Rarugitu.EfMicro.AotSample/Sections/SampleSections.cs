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
        new InsertRangeSection(),
        new ProjectionSection(),
        new OperatorSection(),
        new GroupBySection(),
        new JoinSection(),
        new SetOperationSection(),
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
/// </summary>
internal static class KnownLibraryIssues
{
    /// <summary>
    /// TranslationErrors.Print calls Expression.ToString(). For EF Micro's extension nodes, ExpressionStringBuilder.VisitExtension
    /// calls node.GetType().GetMethod("ToString", Type.EmptyTypes)!, which is null under NativeAOT, so it throws
    /// NullReferenceException. Hit by (a) client evaluation in the final projection, where TryTranslateSql formats the
    /// error of the attempted SQL translation eagerly and the NRE escapes its InvalidOperationException filter, (b) every
    /// untranslatable query (NRE instead of the QRY-8 InvalidOperationException), and (c) PlanCompiler.Compile's
    /// WarningQueryText for plans with 2+ collection nodes (nested collection projections).
    /// </summary>
    public const string ExpressionPrinting = "AOT-1 Expression.ToString() of EF Micro extension nodes throws NullReferenceException (TranslationErrors.Print)";
}
