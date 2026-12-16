using Microsoft.Extensions.DependencyInjection;

namespace Rarugitu.EfMicro.Tests;

/// <summary>Context creation, options and DI (CTX-1..CTX-6).</summary>
public class ContextAndOptionsTests
{
    [Fact]
    public void Context_without_provider_explains_how_to_configure_one()
    {
        using var db = new BareContext();

        var error = Assert.Throws<InvalidOperationException>(() => db.Model);
        Assert.Contains("no database provider is configured for 'BareContext'", error.Message);
        Assert.Contains("UseNpgsql", error.Message);
    }

    [Fact]
    public void OnConfiguring_can_configure_the_provider()
    {
        using var db = new SelfConfiguredContext();

        Assert.Equal("things", db.Model.GetEntityType(typeof(Thing)).TableName);
    }

    [Fact]
    public void AddMicroContext_registers_scoped_context_and_options()
    {
        var services = new ServiceCollection();
        services.AddMicroContext<DiContext>(o => o.UseNpgsql("Host=unused"));
        using var provider = services.BuildServiceProvider();

        using var scope1 = provider.CreateScope();
        using var scope2 = provider.CreateScope();
        var a = scope1.ServiceProvider.GetRequiredService<DiContext>();
        var b = scope1.ServiceProvider.GetRequiredService<DiContext>();
        var c = scope2.ServiceProvider.GetRequiredService<DiContext>();

        Assert.Same(a, b);
        Assert.NotSame(a, c);
        Assert.Same(a.Model, c.Model);
    }

    [Fact]
    public void AddMicroContextFactory_creates_new_contexts()
    {
        var services = new ServiceCollection();
        services.AddMicroContextFactory<DiContext>(o => o.UseSqlServer("Server=unused"));
        using var provider = services.BuildServiceProvider();

        var factory = provider.GetRequiredService<IMicroContextFactory<DiContext>>();
        using var a = factory.CreateContext();
        using var b = factory.CreateContext();

        Assert.NotSame(a, b);
        Assert.NotNull(a.Things);
    }

    [Fact]
    public void Disposed_context_cannot_be_used()
    {
        var db = Contexts.Npgsql();
        db.Dispose();

        Assert.Throws<ObjectDisposedException>(() => db.Set<Product>());
    }

    [Fact]
    public void Query_operators_require_a_micro_query()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new List<Product>().AsQueryable().ToQueryString());

        Assert.Contains("does not come from a MicroContext", error.Message);
    }

    public class Thing
    {
        public int Id { get; set; }
    }

    private sealed class BareContext : MicroContext;

    private sealed class SelfConfiguredContext : MicroContext
    {
        public MicroSet<Thing> Things { get; set; } = null!;

        protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused").UseSnakeCaseNamingConvention();
    }

    public sealed class DiContext(MicroContextOptions<DiContext> options) : MicroContext(options)
    {
        public MicroSet<Thing> Things { get; set; } = null!;
    }
}
