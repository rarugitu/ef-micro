using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

// Own context types: each has its own pipeline and caches, so the cache states these tests rely on are not shared.
public sealed class InfraCrossContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraCrossCachedContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraLifetimeContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraFactoryContext(MicroContextOptions<InfraFactoryContext> options) : LibraryContext(options);

/// <summary>
/// A-5: queries combining queryables of different context instances throw (EF Core's behavior), the non-generic
/// <see cref="IQueryProvider"/> methods name their generic alternatives, <c>AsNoTracking</c> is accepted as a no-op and
/// <c>AddMicroContextFactory</c> registers the context type too (EF Core's <c>AddDbContextFactory</c> does).
/// </summary>
public sealed class InfraQueryApiTests
{
    private static TContext Create<TContext>(Func<MicroContextOptions, TContext> create)
        => create(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

    private static void AssertMultipleContexts(Action query)
    {
        var e = Assert.Throws<InvalidOperationException>(query);
        Assert.Contains("multiple context instances", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Queries_combining_queryables_of_two_context_instances_throw()
    {
        using var a = Create(o => new InfraCrossContext(o));
        using var b = Create(o => new InfraCrossContext(o));
        var otherAuthors = b.Authors;
        var otherVips = b.Authors.Where(x => x.IsVip);

        // A set of the other instance inside the expression tree (the operators embed its expression).
        AssertMultipleContexts(() => a.Authors.Concat(b.Authors).ToQueryString());
        AssertMultipleContexts(() => a.Books.Join(b.Authors, k => k.AuthorId, x => x.Id, (k, x) => x.Name).ToQueryString());
        AssertMultipleContexts(() => a.Authors.Where(x => x.Id > 1).Union(b.Authors.Where(x => x.Id < 9)).ToList());

        // Captured in a closure: the other instance itself, one of its sets, a query over it.
        AssertMultipleContexts(() => a.Books.Where(k => b.Authors.Any(x => x.Id == k.AuthorId)).ToQueryString());
        AssertMultipleContexts(() => a.Books.Where(k => otherAuthors.Any(x => x.Id == k.AuthorId)).ToQueryString());
        AssertMultipleContexts(() => a.Books.Where(k => otherVips.Any(x => x.Id == k.AuthorId)).ToQueryString());
        AssertMultipleContexts(() => a.Books.Count(k => otherVips.Any(x => x.Id == k.AuthorId)));

        // ExecuteUpdate and ExecuteDelete too.
        AssertMultipleContexts(() => a.Books.Where(k => otherAuthors.Any(x => x.Id == k.AuthorId)).DeleteSql());
        AssertMultipleContexts(() => a.Books.Where(k => otherAuthors.Any(x => x.Id == k.AuthorId)).UpdateSql(s => s.SetProperty(k => k.Title, "x")));
    }

    [Fact]
    public void A_cached_query_shape_still_detects_a_queryable_of_another_context_instance()
    {
        using var a = Create(o => new InfraCrossCachedContext(o));
        using var b = Create(o => new InfraCrossCachedContext(o));
        a.UseShapeCache();

        // Each query runs first with queryables of the executing instance, which caches its shape.
        string Union(IQueryable<Author> other) => a.Authors.Union(other).ToQueryString();
        string Captured(IQueryable<Author> other) => a.Books.Where(k => other.Any(x => x.Id == k.AuthorId)).ToQueryString();
        string Composed(IQueryable<Author> other) => a.Books.Where(k => other.Where(x => x.IsVip).Any(x => x.Id == k.AuthorId)).ToQueryString();

        var union = Union(a.Authors);
        var captured = Captured(a.Authors);
        var composed = Composed(a.Authors);
        Assert.Equal(union, Union(a.Authors));
        Assert.Equal(captured, Captured(a.Authors));
        Assert.Equal(composed, Composed(a.Authors));
        var cached = ((Query.QueryPipeline)a.Services.QueryPipeline).CachedShapeCount;

        AssertMultipleContexts(() => Union(b.Authors));
        AssertMultipleContexts(() => Captured(b.Authors));
        AssertMultipleContexts(() => Composed(b.Authors));

        // The instance that executes is fine again afterwards, from the cache.
        Assert.Equal(union, Union(a.Authors));
        Assert.Equal(captured, Captured(a.Authors));
        Assert.Equal(composed, Composed(a.Authors));
        Assert.Equal(cached, ((Query.QueryPipeline)a.Services.QueryPipeline).CachedShapeCount);
    }

    [Fact]
    public void Queries_combining_queryables_of_one_context_instance_work()
    {
        using var db = Create(o => new InfraCrossContext(o));
        var authors = db.Authors;
        var vips = db.Authors.Where(x => x.IsVip);

        Assert.Contains("UNION ALL", db.Authors.Concat(db.Authors).ToQueryString());
        Assert.Contains("INNER JOIN", db.Books.Join(db.Authors, k => k.AuthorId, x => x.Id, (k, x) => x.Name).ToQueryString());
        Assert.Contains("EXISTS", db.Books.Where(k => db.Authors.Any(x => x.Id == k.AuthorId)).ToQueryString());
        Assert.Contains("EXISTS", db.Books.Where(k => authors.Any(x => x.Id == k.AuthorId)).ToQueryString());
        Assert.Contains("\"IsVip\"", db.Books.Where(k => vips.Any(x => x.Id == k.AuthorId)).ToQueryString());

        // A context captured by the model's query filters (FLT-3) is not "another instance": it is rebound.
        Assert.Contains("\"TenantId\"", db.Books.ToQueryString());
    }

    [Fact]
    public void Cached_queries_do_not_keep_context_instances_alive()
    {
        // The model (and the instance its query filters captured) is built by the first instance of the type.
        using var first = Create(o => new InfraLifetimeContext(o));
        _ = first.Books.ToQueryString();

        var instance = RunQueries();
        for (var i = 0; i < 10 && instance.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(instance.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunQueries()
    {
        using var db = Create(o => new InfraLifetimeContext(o));
        var authors = db.Authors;
        _ = db.Books.Where(k => authors.Any(x => x.Id == k.AuthorId)).ToQueryString();
        _ = db.Authors.Concat(db.Authors).ToQueryString();
        _ = db.Books.Where(k => k.Id > 3).DeleteSql();
        return new WeakReference(db);
    }

    [Fact]
    public void The_non_generic_query_provider_methods_name_the_generic_alternatives()
    {
        using var db = LibraryContexts.Npgsql();
        var provider = db.Authors.Provider;
        var expression = db.Authors.Where(a => a.Id > 1).Expression;

        var create = Assert.Throws<NotSupportedException>(() => provider.CreateQuery(expression));
        Assert.Contains("CreateQuery<TElement>", create.Message, StringComparison.Ordinal);
        Assert.Contains("Queryable", create.Message, StringComparison.Ordinal);

        var execute = Assert.Throws<NotSupportedException>(() => provider.Execute(Expression.Call(typeof(Queryable), nameof(Queryable.Count), [typeof(Author)], expression)));
        Assert.Contains("Execute<TResult>", execute.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AsNoTracking_is_accepted_and_changes_nothing()
    {
        using var db = LibraryContexts.Npgsql();
        IQueryable<Author> query = db.Authors.Where(a => a.Id > 1);

        Assert.Same(db.Authors, db.Authors.AsNoTracking());
        Assert.Same(query, query.AsNoTracking());
        Assert.Equal(query.Select(a => a.Name).ToQueryString(), query.AsNoTracking().Select(a => a.Name).ToQueryString());
    }

    [Fact]
    public void AddMicroContextFactory_registers_the_context_type_too()
    {
        static ServiceProvider Build(Action<IServiceCollection> configure)
        {
            var services = new ServiceCollection();
            configure(services);
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        using (var provider = Build(s => s.AddMicroContextFactory<InfraFactoryContext>(o => o.UseNpgsql("Host=unused"))))
        {
            InfraFactoryContext scoped;
            using (var scope = provider.CreateScope())
            {
                scoped = scope.ServiceProvider.GetRequiredService<InfraFactoryContext>();
                Assert.Same(scoped, scope.ServiceProvider.GetRequiredService<InfraFactoryContext>());
            }

            // Disposed with its scope; a new scope gets a new instance, like the factory's.
            Assert.Throws<ObjectDisposedException>(() => scoped.Set<Author>());
            using var other = provider.CreateScope();
            Assert.NotSame(scoped, other.ServiceProvider.GetRequiredService<InfraFactoryContext>());
            using var created = provider.GetRequiredService<IMicroContextFactory<InfraFactoryContext>>().CreateContext();
            Assert.NotSame(scoped, created);
        }

        using (var provider = Build(s => s.AddMicroContextFactory<InfraFactoryContext>(o => o.UseNpgsql("Host=unused"), ServiceLifetime.Transient)))
        {
            using var scope = provider.CreateScope();
            Assert.NotSame(scope.ServiceProvider.GetRequiredService<InfraFactoryContext>(), scope.ServiceProvider.GetRequiredService<InfraFactoryContext>());
        }

        // An existing registration of the context is kept (TryAdd, like EF Core).
        var services = new ServiceCollection();
        services.AddMicroContext<InfraFactoryContext>(o => o.UseNpgsql("Host=unused"), ServiceLifetime.Transient);
        services.AddMicroContextFactory<InfraFactoryContext>(o => o.UseNpgsql("Host=unused"), ServiceLifetime.Scoped);
        var registration = Assert.Single(services, d => d.ServiceType == typeof(InfraFactoryContext));
        Assert.Equal(ServiceLifetime.Transient, registration.Lifetime);
        Assert.Equal(typeof(InfraFactoryContext), registration.ImplementationType);
    }
}
