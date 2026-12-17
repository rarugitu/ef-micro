using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests;

// Own context types, so the cache entries these tests look at are not shared with other tests.
public sealed class ServicesCacheContext(MicroContextOptions options) : LibraryContext(options);

public sealed class ServicesCacheAllocationContext(MicroContextOptions options) : LibraryContext(options);

public sealed class ServicesCacheFailureContext(MicroContextOptions options) : LibraryContext(options)
{
    /// <summary>Makes the next model build throw (one test uses this type).</summary>
    public static bool Fail { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (Fail)
        {
            throw new InvalidOperationException("Configured to fail.");
        }

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>
/// The services of a context type (the model, the query pipeline and its caches) are built once per provider and naming
/// convention and shared by every instance (CTX-3).
/// </summary>
public sealed class ContextServicesCacheTests
{
    private static MicroContextOptions Npgsql(NamingConvention convention = NamingConvention.AsIs)
        => new MicroContextOptionsBuilder().UseNpgsql("Host=unused").UseNamingConvention(convention).Options;

    [Fact]
    public void Instances_share_the_services_of_their_provider_and_naming_convention()
    {
        using var a = new ServicesCacheContext(Npgsql());
        using var b = new ServicesCacheContext(Npgsql());
        using var snake = new ServicesCacheContext(Npgsql(NamingConvention.SnakeCase));
        using var snakeAgain = new ServicesCacheContext(Npgsql(NamingConvention.SnakeCase));
        using var sqlServer = new ServicesCacheContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Same(a.Services, b.Services);
        Assert.Same(snake.Services, snakeAgain.Services);
        Assert.NotSame(a.Services, snake.Services);
        Assert.NotSame(a.Services, sqlServer.Services);
        Assert.NotSame(snake.Services, sqlServer.Services);
        Assert.Equal("Authors", a.Model.FindEntityType(typeof(Author))!.TableName);
        Assert.Equal("authors", snake.Model.FindEntityType(typeof(Author))!.TableName);
    }

    [Fact]
    public void A_failed_build_is_not_cached_and_does_not_affect_the_other_entries()
    {
        using var asIs = new ServicesCacheFailureContext(Npgsql());
        var services = asIs.Services;

        ServicesCacheFailureContext.Fail = true;
        try
        {
            using var failing = new ServicesCacheFailureContext(Npgsql(NamingConvention.SnakeCase));
            Assert.Throws<InvalidOperationException>(() => failing.Services);
        }
        finally
        {
            ServicesCacheFailureContext.Fail = false;
        }

        using var again = new ServicesCacheFailureContext(Npgsql());
        using var fixedUp = new ServicesCacheFailureContext(Npgsql(NamingConvention.SnakeCase));
        Assert.Same(services, again.Services);
        Assert.Equal("authors", fixedUp.Model.FindEntityType(typeof(Author))!.TableName);
    }

    [Fact]
    public void Finding_the_services_of_a_new_instance_does_not_allocate()
    {
        var options = Npgsql();
        using var first = new ServicesCacheAllocationContext(options);
        var services = first.Services;
        using var db = new ServicesCacheAllocationContext(options);
        _ = ContextServices.GetOrCreate(db, options); // compiled before measuring

        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = ContextServices.GetOrCreate(db, options);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(services, found);
        Assert.Equal(0, allocated);
    }
}
