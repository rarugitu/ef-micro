using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>CTX: context, configuration and DI.</summary>
public abstract class CtxSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private string UnreachableConnectionString => Fixture.IsSqlServer
        ? "Server=127.0.0.1,1;Database=nowhere;User Id=nobody;Password=nothing;Connect Timeout=2;TrustServerCertificate=true"
        : "Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Password=nothing;Timeout=2";

    private ServiceProvider BuildServices(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        register(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    // ------------------------------------------------------------------ CTX-1

    [Fact]
    [Trait("Requirement", "CTX-1")]
    public async Task Set_properties_are_wired_for_auto_properties_init_properties_and_Set_calls()
    {
        await using var db = Fixture.Shop();

        Assert.NotNull(db.Customers);
        Assert.NotNull(db.Orders);
        Assert.NotNull(db.OrderLines);
        Assert.Equal(5, await db.Customers.CountAsync(Ct));
        Assert.Equal(7, await db.Orders.CountAsync(Ct));
        Assert.Equal(8, await db.OrderLines.CountAsync(Ct));
        Assert.Equal(3, await db.Set<Category>().CountAsync(Ct));
        Assert.Equal(5, await db.Set<Customer>().CountAsync(Ct));
    }

    // ------------------------------------------------------------------ CTX-2

    [Fact]
    [Trait("Requirement", "CTX-2")]
    public async Task AddMicroContext_registers_a_scoped_context_with_singleton_options()
    {
        await using var provider = BuildServices(s => s.AddMicroContext<ShopDb>(o => Fixture.UseProvider(o)));

        ShopDb a1, a2, b1;
        MicroContextOptions<ShopDb> optionsA, optionsB;
        await using (var scopeA = provider.CreateAsyncScope())
        {
            a1 = scopeA.ServiceProvider.GetRequiredService<ShopDb>();
            a2 = scopeA.ServiceProvider.GetRequiredService<ShopDb>();
            optionsA = scopeA.ServiceProvider.GetRequiredService<MicroContextOptions<ShopDb>>();
            Assert.Equal(5, await a1.Customers.CountAsync(Ct));
        }

        await using (var scopeB = provider.CreateAsyncScope())
        {
            b1 = scopeB.ServiceProvider.GetRequiredService<ShopDb>();
            optionsB = scopeB.ServiceProvider.GetRequiredService<MicroContextOptions<ShopDb>>();
            Assert.Equal(7, await b1.Orders.CountAsync(Ct));
        }

        Assert.Same(a1, a2);
        Assert.NotSame(a1, b1);
        Assert.Same(optionsA, optionsB);
        Assert.Same(a1.Model, b1.Model);
    }

    [Fact]
    [Trait("Requirement", "CTX-2")]
    public async Task AddMicroContext_honors_a_transient_lifetime()
    {
        await using var provider = BuildServices(s => s.AddMicroContext<ShopDb>(o => Fixture.UseProvider(o), ServiceLifetime.Transient));
        await using var scope = provider.CreateAsyncScope();

        var first = scope.ServiceProvider.GetRequiredService<ShopDb>();
        var second = scope.ServiceProvider.GetRequiredService<ShopDb>();

        Assert.NotSame(first, second);
        Assert.Equal(3, await second.Carriers.CountAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "CTX-2")]
    public async Task A_context_configured_only_in_OnConfiguring_works_without_DI()
    {
        var connectionString = Fixture.ConnectionString;
        await using var db = new ConfiguringDb(b => Fixture.UseConnectionString(b, connectionString));

        Assert.Equal(["Kraków", "Oslo"], (await db.Cities.Where(c => c.Population >= 700000).ToListAsync(Ct)).Select(c => c.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "CTX-2")]
    [Trait("Requirement", "MAP-4")]
    public async Task OnConfiguring_adds_to_options_passed_to_the_constructor()
    {
        await using var db = new SnakeViaOnConfiguringDb(Fixture.Options<SnakeViaOnConfiguringDb>());

        Assert.Equal("Hello World", (await db.BlogPosts.SingleAsync(p => p.Meta.Slug == "hello-world", Ct)).BlogTitle);
    }

    [Fact]
    [Trait("Requirement", "CTX-2")]
    public async Task A_context_without_a_provider_fails_with_a_clear_error_on_first_use()
    {
        await using var db = new ConfiguringDb(_ => { });

        var error = await ThrowsSpecAsync(() => db.Cities.ToListAsync(Ct));

        Assert.Contains("provider", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ CTX-3

    [Fact]
    [Trait("Requirement", "CTX-3")]
    public async Task Creating_a_context_and_composing_queries_never_touches_the_database()
    {
        var builder = new MicroContextOptionsBuilder<ShopDb>();
        Fixture.UseConnectionString(builder, UnreachableConnectionString);
        var options = builder.Options;

        await using var db = new ShopDb(options);
        var query = db.Orders.Where(o => o.Total > 10m).OrderBy(o => o.Id);
        var sql = query.ToQueryString();
        var model = db.Model;

        Assert.Contains("Orders", sql);
        Assert.NotNull(model.FindEntityType(typeof(Order)));
        await ThrowsSpecAsync(() => query.ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "CTX-3")]
    public async Task The_model_is_built_once_per_context_type_and_shared()
    {
        await using var first = Fixture.Shop();
        await using var second = Fixture.Shop();
        await using var other = Fixture.Write();

        Assert.Same(first.Model, second.Model);
        Assert.NotSame(first.Model, other.Model);
        Assert.Null(first.Model.FindEntityType(typeof(Gadget)));
    }

    [Fact]
    [Trait("Requirement", "CTX-3")]
    public async Task Creating_many_contexts_is_cheap()
    {
        var options = Fixture.Options<ShopDb>();
        await using (var warm = new ShopDb(options))
        {
            _ = warm.Model;
        }

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++)
        {
            using var db = new ShopDb(options);
        }

        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"10,000 contexts took {stopwatch.Elapsed}.");
    }

    // ------------------------------------------------------------------ CTX-4

    [Fact]
    [Trait("Requirement", "CTX-4")]
    public async Task One_context_runs_different_queries_concurrently_outside_a_transaction()
    {
        await using var db = Fixture.Shop();

        var customers = db.Customers.ToListAsync(Ct);
        var orders = db.Orders.CountAsync(Ct);
        var lines = db.OrderLines.SumAsync(l => l.Quantity, Ct);
        var any = db.Carriers.AnyAsync(s => s.Name == "Unused", Ct);
        var first = db.Products.FirstAsync(p => p.Sku == "SKU-3", Ct);
        await Task.WhenAll(customers, orders, lines, any, first);

        Assert.Equal(5, (await customers).Count);
        Assert.Equal(7, await orders);
        Assert.Equal(16, await lines);
        Assert.True(await any);
        Assert.Equal("Lamp", (await first).Name);
    }

    [Fact]
    [Trait("Requirement", "CTX-4")]
    public async Task One_context_runs_concurrent_writes_and_reads_outside_a_transaction()
    {
        await using var db = Fixture.Write();
        var name = Unique("ctx4");

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = i }, Ct)));
        var counts = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => db.PlainRows.CountAsync(r => r.Name == name, Ct)));

        Assert.All(counts, c => Assert.Equal(20, c));
    }

    [Fact]
    [Trait("Requirement", "CTX-4")]
    public async Task Streaming_two_queries_at_once_on_one_context()
    {
        await using var db = Fixture.Shop();
        await using var customers = db.Customers.AsAsyncEnumerable().GetAsyncEnumerator(Ct);
        await using var orders = db.Orders.AsAsyncEnumerable().GetAsyncEnumerator(Ct);
        int customerCount = 0, orderCount = 0;

        while (true)
        {
            var c = await customers.MoveNextAsync();
            var o = await orders.MoveNextAsync();
            customerCount += c ? 1 : 0;
            orderCount += o ? 1 : 0;
            if (!c && !o)
            {
                break;
            }
        }

        Assert.Equal((5, 7), (customerCount, orderCount));
    }

    // ------------------------------------------------------------------ CTX-5

    [Fact]
    [Trait("Requirement", "CTX-5")]
    public async Task Provider_accepts_a_connection_string()
    {
        var builder = new MicroContextOptionsBuilder<ShopDb>();
        Fixture.UseConnectionString(builder, Fixture.ConnectionString);
        await using var db = new ShopDb(builder.Options);

        Assert.Equal(5, await db.Customers.CountAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "CTX-5")]
    public async Task Provider_accepts_a_data_source()
    {
        Assert.SkipWhen(Fixture is not PostgreSqlSpecFixture, "DbDataSource is the PostgreSQL entry point (NpgsqlDataSource).");
        var dataSource = ((PostgreSqlSpecFixture)Fixture).DataSource;
        await using var db = new ShopDb(new MicroContextOptionsBuilder<ShopDb>().UseNpgsql(dataSource).Options);

        Assert.Equal(7, await db.Orders.CountAsync(Ct));
        Assert.Equal(5, await db.Customers.CountAsync(Ct));
    }

    // ------------------------------------------------------------------ CTX-6

    [Fact]
    [Trait("Requirement", "CTX-6")]
    public async Task AddMicroContextFactory_creates_independent_contexts()
    {
        await using var provider = BuildServices(s => s.AddMicroContextFactory<ShopDb>(o => Fixture.UseProvider(o)));
        var factory = provider.GetRequiredService<IMicroContextFactory<ShopDb>>();

        await using var first = factory.CreateContext();
        await using var second = factory.CreateContext();

        Assert.NotSame(first, second);
        Assert.Same(factory, provider.GetRequiredService<IMicroContextFactory<ShopDb>>());
        Assert.Equal(5, await first.Customers.CountAsync(Ct));
        Assert.Equal(7, await second.Orders.CountAsync(Ct));
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlCtxSpecTests(PostgreSqlSpecFixture fixture) : CtxSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerCtxSpecTests(SqlServerSpecFixture fixture) : CtxSpecTests(fixture);
