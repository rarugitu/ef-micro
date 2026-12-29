using Microsoft.CodeAnalysis;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>EFM1014 (F56): a query filter that captures a value without reading it through the context.</summary>
public sealed class GenFilterCaptureTests
{
    private const string Types =
        """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using Rarugitu.EfMicro;

        public class Order { public int Id { get; set; } public int TenantId { get; set; } public bool IsDeleted { get; set; } }
        public class Member { public int Id { get; set; } public int UserId { get; set; } public int TenantId { get; set; } }
        public interface ITenant { int Id { get; } }
        public interface ITenantSource { int TenantId { get; } }
        public class Settings { public int Region { get; set; } public static int Current { get; set; } public ITenantSource Source { get; set; } = null!; }

        """;

    /// <summary>A context whose <c>OnModelCreating</c> has <paramref name="body"/>.</summary>
    private static string InContext(string body)
        => Types + "public class Db(ITenant service, Settings settings) : MicroContext, ITenantSource { public int TenantId => service.Id; private readonly ITenant _tenant = service;"
           + " public MicroSet<Order> Orders { get; set; } = null!; public MicroSet<Member> Members { get; set; } = null!; private int Current() => _tenant.Id;"
           + " protected override void OnModelCreating(ModelBuilder modelBuilder) { var order = modelBuilder.Entity<Order>(); " + body + " } }";

    /// <summary>A configuration class with the constructor <paramref name="parameters"/>, in a project with or without a context.</summary>
    private static string InConfiguration(string parameters, string filter, bool withContext = true)
        => Types + (withContext ? "public class Db : MicroContext, ITenantSource { public int TenantId { get; set; } public MicroSet<Order> Orders { get; set; } = null!; }\n" : string.Empty)
           + "public class OrderConfig(" + parameters + ") : IEntityTypeConfiguration<Order> { public void Configure(EntityTypeBuilder<Order> builder) => builder.HasQueryFilter(" + filter + "); }";

    private static async Task<IReadOnlyList<string>> Analyze(string source)
    {
        var diagnostics = await GeneratorHarness.AnalyzeAsync(source, new FilterCaptureAnalyzer());
        Assert.All(diagnostics, d => Assert.Equal(("EFM1014", DiagnosticSeverity.Error), (d.Id, d.Severity)));
        return [.. diagnostics.Where(d => !d.IsSuppressed).OrderBy(d => d.Location.SourceSpan.Start).Select(d => d.GetMessage().Split('\'')[1])];
    }

    [Theory]
    [InlineData("var tenant = _tenant; order.HasQueryFilter(o => o.TenantId == tenant.Id);", "tenant.Id")]
    [InlineData("var id = _tenant.Id; order.HasQueryFilter(\"Tenant\", o => o.TenantId == id, applyToWrites: true);", "id")]
    [InlineData("int? id = _tenant.Id; order.HasQueryFilter(o => id == null || o.TenantId == id.Value);", "id,id.Value")]
    [InlineData("var allowed = new List<int> { 1 }; order.HasQueryFilter(o => allowed.Contains(o.TenantId));", "allowed")]
    [InlineData("Func<int> current = () => TenantId; order.HasQueryFilter(o => o.TenantId == current());", "current")]
    [InlineData("var user = 5; order.HasQueryFilter(o => Members.Any(m => m.UserId == user && m.TenantId == o.TenantId));", "user")]
    [InlineData("var s = settings; modelBuilder.Entity<Order>(b => b.HasQueryFilter(o => o.TenantId == s.Region));", "s.Region")]
    public async Task Reported_in_a_context(string body, string captured) => Assert.Equal(captured.Split(','), await Analyze(InContext(body)));

    [Theory]
    [InlineData("order.HasQueryFilter(o => o.TenantId == TenantId);")]
    [InlineData("order.HasQueryFilter(o => o.TenantId == _tenant.Id);")]
    [InlineData("order.HasQueryFilter(o => o.TenantId == service.Id && o.Id > settings.Region);")] // primary constructor parameters are fields of the context
    [InlineData("order.HasQueryFilter(o => o.TenantId == Current());")]
    [InlineData("var self = this; order.HasQueryFilter(o => o.TenantId == self.TenantId);")]
    [InlineData("ITenantSource source = this; order.HasQueryFilter(o => o.TenantId == source.TenantId);")]
    [InlineData("const int Id = 5; order.HasQueryFilter(o => o.TenantId == Id && o.Id > Settings.Current);")]
    [InlineData("var own = Members.Where(m => m.UserId == TenantId).Select(m => m.TenantId); order.HasQueryFilter(o => own.Contains(o.TenantId));")]
    [InlineData("var s = settings; order.HasQueryFilter(o => o.TenantId == MicroFilter.Shared(s.Region));")]
    [InlineData("var s = settings; order.HasQueryFilter(o => o.TenantId == s.Source.TenantId);")] // may be this context: left to the model builder
    [InlineData("order.HasQueryFilter(null);")]
    [InlineData("var tenant = 5; order.HasQueryFilter(o => o.TenantId == nameof(tenant).Length);")]
    [InlineData("var id = 5; var q = Orders.Where(o => o.TenantId == id);")] // a query, not a filter
    public async Task Not_reported_in_a_context(string body) => Assert.Empty(await Analyze(InContext(body)));

    [Theory]
    [InlineData("ITenant tenant", "o => o.TenantId == tenant.Id", "tenant.Id")]
    [InlineData("int id", "o => o.TenantId == id", "id")]
    [InlineData("Settings settings", "o => o.TenantId == settings.Region", "settings.Region")]
    public async Task Reported_in_a_configuration_class(string parameters, string filter, string captured)
        => Assert.Equal([captured], await Analyze(InConfiguration(parameters, filter)));

    [Theory]
    [InlineData("Db db", "o => o.TenantId == db.TenantId", true)]
    [InlineData("ITenantSource source", "o => o.TenantId == source.TenantId", true)] // the context implements it
    [InlineData("ITenant tenant", "o => o.TenantId == tenant.Id", false)] // the context is in another project and may implement it
    [InlineData("int region", "o => o.TenantId == MicroFilter.Shared(region)", true)]
    public async Task Not_reported_in_a_configuration_class(string parameters, string filter, bool withContext)
        => Assert.Empty(await Analyze(InConfiguration(parameters, filter, withContext)));

    [Fact]
    public async Task A_member_of_the_configuration_class_is_reported()
        => Assert.Equal(
            ["Region", "Current()"],
            await Analyze(InConfiguration("int region", "o => o.TenantId == Region && o.Id == Current()").Replace("public void Configure", "private int Region => region; private int Current() => region; public void Configure", StringComparison.Ordinal)));
}
