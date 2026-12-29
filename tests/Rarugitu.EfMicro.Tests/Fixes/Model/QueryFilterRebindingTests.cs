namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// S-1 (FLT-3): a query filter that reaches the context that built the model through a closure, a configuration
/// instance or a static helper's parameter reads the executing context's values, not the first instance's.
/// </summary>
public class QueryFilterRebindingTests
{
    private static MicroContextOptions Options(bool postgres)
    {
        var builder = new MicroContextOptionsBuilder();
        return postgres ? builder.UseNpgsql("Host=unused").Options : builder.UseSqlServer("Server=unused").Options;
    }

    /// <summary>The value the filter parameter is sent with, read from ToQueryString's parameter declarations.</summary>
    private static string FilterValue(string sql)
    {
        var line = sql.Split('\n').Single(l => l.StartsWith("-- @__ef_filter_", StringComparison.Ordinal) || l.StartsWith("DECLARE @__ef_filter_", StringComparison.Ordinal));
        return line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim().TrimEnd(';').Trim('\'');
    }

    private static void AssertPerInstance<TContext>(Func<MicroContextOptions, int, TContext> create, Func<TContext, IQueryable<MfTenantOrder>> query, bool postgres)
        where TContext : MicroContext
    {
        using var first = create(Options(postgres), 1);
        using var second = create(Options(postgres), 2);

        // The second instance builds nothing: the model (and its filter) comes from the cache filled by the first.
        var firstSql = query(first).ToQueryString();
        var secondSql = query(second).ToQueryString();

        Assert.Equal("1", FilterValue(firstSql));
        Assert.Equal("2", FilterValue(secondSql));
        Assert.Equal("1", FilterValue(query(first).ToQueryString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Configuration_class_with_primary_constructor_parameter(bool postgres)
        => AssertPerInstance((o, t) => new MfPrimaryCtorDb(o) { TenantId = t }, db => db.Orders, postgres);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Configuration_class_with_context_field(bool postgres)
        => AssertPerInstance((o, t) => new MfFieldConfigDb(o) { TenantId = t }, db => db.Orders, postgres);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Static_helper_parameter(bool postgres)
        => AssertPerInstance((o, t) => new MfStaticHelperDb(o) { TenantId = t }, db => db.Orders, postgres);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Local_copy_of_this_and_interface_typed_variable(bool postgres)
    {
        AssertPerInstance((o, t) => new MfLocalCopyDb(o) { TenantId = t }, db => db.Orders, postgres);
        AssertPerInstance((o, t) => new MfInterfaceDb(o) { TenantId = t }, db => db.Orders, postgres);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Context_passed_to_a_static_method_inside_the_filter(bool postgres)
        => AssertPerInstance((o, t) => new MfMethodArgumentDb(o) { TenantId = t }, db => db.Orders, postgres);

    [Fact]
    public void Context_member_holding_a_back_reference_is_still_read_per_instance()
        => AssertPerInstance((o, t) => new MfBackReferenceDb(o, t), db => db.Orders, postgres: true);

    [Fact]
    public void Configuration_that_holds_the_context_but_filters_on_a_shared_value_is_valid()
    {
        using var db = new MfUnrelatedCaptureDb(Options(postgres: true));
        Assert.Contains("__ef_filter_", db.Orders.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Filter_built_in_OnModelCreating_with_this_still_works()
        => AssertPerInstance((o, t) => new MfThisDb(o) { TenantId = t }, db => db.Orders, postgres: true);

    [Theory]
    [InlineData(typeof(MfPropertyOnConfigDb), "Tenant")]
    [InlineData(typeof(MfMethodOnConfigDb), "CurrentTenant()")]
    [InlineData(typeof(MfDelegateDb), "Invoke")]
    public void Context_reached_through_something_that_cannot_be_rebound_is_a_model_error(Type contextType, string expression)
    {
        using var db = (MicroContext)Activator.CreateInstance(contextType, Options(postgres: true))!;
        var message = Assert.Throws<InvalidOperationException>(() => db.Model).Message;

        Assert.Contains($"the model for context '{contextType.Name}' is invalid", message);
        Assert.Contains("'MfTenantOrder'", message);
        Assert.Contains("cannot be rebound to the executing context", message);
        Assert.Contains(expression, message);
        Assert.Contains("FLT-3", message);
    }
}

public class MfTenantOrder
{
    public int Id { get; set; }

    public int TenantId { get; set; }

    public bool IsDeleted { get; set; }
}

public interface IMfTenantSource
{
    int TenantId { get; }
}

public abstract class MfTenantDbBase(MicroContextOptions options) : MicroContext(options), IMfTenantSource
{
    public int TenantId { get; set; }

    public MicroSet<MfTenantOrder> Orders { get; set; } = null!;
}

internal sealed class MfPrimaryCtorConfig(MfTenantDbBase db) : IEntityTypeConfiguration<MfTenantOrder>
{
    public void Configure(EntityTypeBuilder<MfTenantOrder> builder) => builder.HasQueryFilter(o => o.TenantId == db.TenantId);
}

internal sealed class MfFieldConfig : IEntityTypeConfiguration<MfTenantOrder>
{
    private readonly MfTenantDbBase _db;

    public MfFieldConfig(MfTenantDbBase db) => _db = db;

    public void Configure(EntityTypeBuilder<MfTenantOrder> builder) => builder.HasQueryFilter("Tenant", o => o.TenantId == _db.TenantId, applyToWrites: true);
}

internal static class MfFilters
{
    public static void Apply(ModelBuilder modelBuilder, MfTenantDbBase db)
        => modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == db.TenantId);

    public static int Same(int value) => value;
}

public sealed class MfPrimaryCtorDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new MfPrimaryCtorConfig(this));
}

public sealed class MfFieldConfigDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new MfFieldConfig(this));
}

public sealed class MfStaticHelperDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => MfFilters.Apply(modelBuilder, this);
}

public sealed class MfLocalCopyDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var self = this;
        modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == self.TenantId);
    }
}

public sealed class MfInterfaceDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        IMfTenantSource source = this;
        modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == source.TenantId);
    }
}

public sealed class MfMethodArgumentDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var db = this;
        modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == MfFilters.Same(db.TenantId));
    }
}

public sealed class MfThisDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == TenantId);
}

/// <summary>A context member that refers back to the context: the chain starts at the context, so it is rebound.</summary>
public sealed class MfBackReferenceDb : MfTenantDbBase
{
    private readonly MfTenantHolder _holder;

    public MfBackReferenceDb(MicroContextOptions options, int tenantId)
        : base(options)
    {
        TenantId = tenantId;
        _holder = new MfTenantHolder(this);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == _holder.Tenant);
}

public sealed class MfTenantHolder(MfTenantDbBase db)
{
    public int Tenant => db.TenantId;
}

internal sealed class MfUnrelatedCaptureConfig(MfTenantDbBase db) : IEntityTypeConfiguration<MfTenantOrder>
{
    public MfTenantDbBase Db { get; } = db;

    public void Configure(EntityTypeBuilder<MfTenantOrder> builder)
    {
        var deleted = false;
        builder.HasQueryFilter(o => o.IsDeleted == MicroFilter.Shared(deleted));
    }
}

public sealed class MfUnrelatedCaptureDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new MfUnrelatedCaptureConfig(this));
}

internal sealed class MfPropertyOnConfig(MfTenantDbBase db) : IEntityTypeConfiguration<MfTenantOrder>
{
    private int Tenant => db.TenantId;

    public void Configure(EntityTypeBuilder<MfTenantOrder> builder) => builder.HasQueryFilter(o => o.TenantId == Tenant);
}

public sealed class MfPropertyOnConfigDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new MfPropertyOnConfig(this));
}

internal sealed class MfMethodOnConfig(MfTenantDbBase db) : IEntityTypeConfiguration<MfTenantOrder>
{
    public void Configure(EntityTypeBuilder<MfTenantOrder> builder) => builder.HasQueryFilter(o => o.TenantId == CurrentTenant());

    private int CurrentTenant() => db.TenantId;
}

public sealed class MfMethodOnConfigDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new MfMethodOnConfig(this));
}

public sealed class MfDelegateDb(MicroContextOptions options) : MfTenantDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        Func<int> tenant = () => TenantId;
        modelBuilder.Entity<MfTenantOrder>().HasQueryFilter(o => o.TenantId == tenant());
    }
}
