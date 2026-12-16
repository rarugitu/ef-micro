using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using EfMicro.Benchmarks.Shared;

namespace EfMicro.Benchmarks.Infrastructure;

public static class BenchmarkConfig
{
    /// <summary>
    /// <paramref name="quick"/>: <see cref="Job.ShortRun"/> (1 launch, 3 warm-up and 3 measured iterations) for local
    /// checks. Otherwise BenchmarkDotNet's default job, for numbers worth publishing.
    /// </summary>
    /// <remarks>
    /// The connection string reaches the child processes through the host's environment, which they inherit, and not
    /// through <c>Job.WithEnvironmentVariables</c>: job characteristics are printed in every summary, password included.
    /// </remarks>
    public static IConfig Create(bool quick, string connectionString, string provider)
    {
        Environment.SetEnvironmentVariable(BenchmarkServer.ConnectionVariable, connectionString);
        Environment.SetEnvironmentVariable(BenchmarkProvider.ProviderVariable, provider);
        var job = (quick ? Job.ShortRun : Job.Default).WithId(quick ? "Quick" : "Default");

        return ManualConfig.Create(DefaultConfig.Instance)
            .AddJob(job)
            .AddDiagnoser(MemoryDiagnoser.Default)
            .AddColumn(CategoriesColumn.Default)
            .AddExporter(JsonExporter.Brief)
            .AddLogicalGroupRules(BenchmarkLogicalGroupRule.ByCategory)
            .HideColumns(Column.Error, Column.StdDev, Column.RatioSD)
            .WithSummaryStyle(SummaryStyle.Default.WithRatioStyle(RatioStyle.Value))
            .WithOption(ConfigOptions.JoinSummary, true)
            .WithOption(ConfigOptions.DisableLogFile, false);
    }
}
