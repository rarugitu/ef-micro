using System.Linq.Expressions;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// F56 (FLT-3): the model is built once, so what a filter captures other than through the context stays the first
/// instance's. That is a model error, unless <see cref="MicroFilter.Shared{T}"/> says that every context shares the value.
/// </summary>
public class QueryFilterCapturedValueTests
{
    private static MicroContextOptions Options(ILoggerFactory? logger = null)
    {
        var builder = new MicroContextOptionsBuilder().UseNpgsql("Host=unused");
        return (logger is null ? builder : builder.UseLoggerFactory(logger)).Options;
    }

    [Theory]
    [InlineData(typeof(McLocalServiceDb), "tenant.Id")]
    [InlineData(typeof(McLocalValueDb), "id")]
    [InlineData(typeof(McConfigurationDb), "tenant.Id")]
    [InlineData(typeof(McConfigurationMethodDb), "Current()")]
    [InlineData(typeof(McDelegateDb), "current")]
    [InlineData(typeof(McListDb), "allowed")]
    [InlineData(typeof(McCapturedQueryDb), "id")]
    public void A_captured_value_is_a_model_error(Type contextType, string expression)
    {
        using var db = (McDbBase)Activator.CreateInstance(contextType, Options(), new McTenant(1))!;
        var message = Assert.Throws<InvalidOperationException>(() => db.Model).Message;

        Assert.Contains("The query filter 'Tenant' on 'MfTenantOrder'", message, StringComparison.Ordinal);
        Assert.Contains($"uses the captured value '{expression}'", message, StringComparison.Ordinal);
        Assert.Contains("first", message, StringComparison.Ordinal);
        Assert.Contains("MicroFilter.Shared(", message, StringComparison.Ordinal);
        Assert.Contains("FLT-3", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(McContextFieldDb))]
    [InlineData(typeof(McPrimaryConstructorDb))]
    public void A_service_read_through_the_context_is_read_per_instance(Type contextType)
    {
        string Sql(int tenant)
        {
            using var db = (McDbBase)Activator.CreateInstance(contextType, Options(), new McTenant(tenant))!;
            return db.Orders.ToQueryString();
        }

        Assert.Contains("='1'", Sql(1), StringComparison.Ordinal);
        Assert.Contains("='2'", Sql(2), StringComparison.Ordinal);
    }

    [Fact]
    public void Constants_and_static_members_are_allowed()
    {
        using var db = new McConstantDb(Options(), new McTenant(1));
        McConstantDb.Current = 3;
        Assert.Contains("='3'", db.Orders.ToQueryString(), StringComparison.Ordinal);
        McConstantDb.Current = 4;
        Assert.Contains("='4'", db.Orders.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_allows_a_captured_value_with_a_warning()
    {
        using var logger = new McLoggerFactory();
        using var db = new McSharedDb(Options(logger), new McTenant(7));
        Assert.Contains("='7'", db.Orders.ToQueryString(), StringComparison.Ordinal);
        using var second = new McSharedDb(Options(logger), new McTenant(8));
        Assert.Contains("='7'", second.Orders.ToQueryString(), StringComparison.Ordinal);

        var warning = Assert.Single(logger.Messages, m => m.Id == MicroEventId.SharedFilterValueWarning);
        Assert.Contains("'Tenant' on 'MfTenantOrder'", warning.Text, StringComparison.Ordinal);
        Assert.Contains("uses 'tenant.Id'", warning.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_does_not_allow_a_value_that_reaches_the_context()
    {
        using var db = new McSharedContextDb(Options(), new McTenant(1));
        Assert.Contains("cannot be rebound", Assert.Throws<InvalidOperationException>(() => db.Model).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_around_a_value_of_the_context_is_read_per_instance_without_a_warning()
    {
        using var logger = new McLoggerFactory();
        using var first = new McSharedMemberDb(Options(logger), new McTenant(1));
        using var second = new McSharedMemberDb(Options(logger), new McTenant(2));
        Assert.Contains("='1'", first.Orders.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("='2'", second.Orders.ToQueryString(), StringComparison.Ordinal);
        Assert.DoesNotContain(logger.Messages, m => m.Id == MicroEventId.SharedFilterValueWarning);
    }

    [Fact]
    public void A_constant_of_any_value_type_in_a_hand_built_filter_is_allowed()
    {
        using var db = new McHandBuiltDb(Options(), new McTenant(1));
        Assert.Contains("WHERE", db.Orders.ToQueryString(), StringComparison.Ordinal);
    }

    private sealed class McLoggerFactory : ILoggerFactory, ILogger
    {
        public List<(EventId Id, string Text)> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add((eventId, formatter(state, exception)));
    }
}

public interface IMcTenant
{
    int Id { get; }
}

public sealed class McTenant(int id) : IMcTenant
{
    public int Id { get; } = id;
}

public abstract class McDbBase(MicroContextOptions options, IMcTenant tenant) : MicroContext(options)
{
    protected IMcTenant Service { get; } = tenant;

    public MicroSet<MfTenantOrder> Orders { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Configure(modelBuilder.Entity<MfTenantOrder>());

    protected abstract void Configure(EntityTypeBuilder<MfTenantOrder> order);
}

public sealed class McLocalServiceDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var tenant = Service;
        order.HasQueryFilter("Tenant", o => o.TenantId == tenant.Id);
    }
}

public sealed class McLocalValueDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var id = Service.Id;
        order.HasQueryFilter("Tenant", o => o.TenantId == id);
    }
}

public sealed class McConfigurationDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order) => new Configuration(Service).Configure(order);

    private sealed class Configuration(IMcTenant tenant) : IEntityTypeConfiguration<MfTenantOrder>
    {
        public void Configure(EntityTypeBuilder<MfTenantOrder> builder) => builder.HasQueryFilter("Tenant", o => o.TenantId == tenant.Id);
    }
}

public sealed class McConfigurationMethodDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order) => new Configuration(Service).Configure(order);

    private sealed class Configuration(IMcTenant tenant) : IEntityTypeConfiguration<MfTenantOrder>
    {
        public void Configure(EntityTypeBuilder<MfTenantOrder> builder) => builder.HasQueryFilter("Tenant", o => o.TenantId == Current());

        private int Current() => tenant.Id;
    }
}

public sealed class McDelegateDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var tenant = Service;
        Func<int> current = () => tenant.Id;
        order.HasQueryFilter("Tenant", o => o.TenantId == current());
    }
}

public sealed class McListDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var allowed = new List<int> { Service.Id };
        order.HasQueryFilter("Tenant", o => allowed.Contains(o.TenantId));
    }
}

public sealed class McCapturedQueryDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var id = Service.Id;
        var own = Set<MfMembershipRow>().Where(m => m.UserId == id).Select(m => m.TenantId);
        order.HasQueryFilter("Tenant", o => own.Contains(o.TenantId));
    }
}

public sealed class McContextFieldDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order) => order.HasQueryFilter("Tenant", o => o.TenantId == Service.Id);
}

public sealed class McPrimaryConstructorDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order) => order.HasQueryFilter("Tenant", o => o.TenantId == service.Id);
}

public sealed class McConstantDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    public static int Current { get; set; }

    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        const bool Deleted = false;
        order.HasQueryFilter("Tenant", o => o.TenantId == Current && o.IsDeleted == Deleted);
    }
}

public sealed class McSharedDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var tenant = Service;
        order.HasQueryFilter("Tenant", o => o.TenantId == MicroFilter.Shared(tenant.Id));
    }
}

public sealed class McSharedMemberDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order) => order.HasQueryFilter("Tenant", o => o.TenantId == MicroFilter.Shared(Service.Id));
}

public readonly record struct McTenantId(int Value);

public sealed class McHandBuiltDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        var row = Expression.Parameter(typeof(MfTenantOrder), "o");
        var tenant = Expression.Property(Expression.Constant(new McTenantId(3)), nameof(McTenantId.Value));
        order.HasQueryFilter("Tenant", Expression.Lambda<Func<MfTenantOrder, bool>>(Expression.Equal(Expression.Property(row, nameof(MfTenantOrder.TenantId)), tenant), row));
    }
}

public sealed class McSharedContextDb(MicroContextOptions options, IMcTenant service) : McDbBase(options, service)
{
    protected override void Configure(EntityTypeBuilder<MfTenantOrder> order)
    {
        Func<int> current = () => Service.Id;
        order.HasQueryFilter("Tenant", o => o.TenantId == MicroFilter.Shared(current()));
    }
}
