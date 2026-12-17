using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>A pipeline of its own: the shape cache tests below turn the shape cache on for <see cref="LibraryContext"/>'s.</summary>
public sealed class ShapeActivationContext(MicroContextOptions options) : LibraryContext(options);

/// <summary>
/// The shape cache in front of the plan cache (QRY-10): a warm query skips parameter extraction, yet every execution
/// must see its own captured values, exactly as the regular extraction would produce them.
/// </summary>
[Collection(PlanCacheCollection.Name)]
public sealed class QueryShapeCacheTests
{
    public QueryShapeCacheTests()
    {
        // The pipeline would start using the shape cache only once a query runs again: these tests use it from the start.
        using var db = LibraryContexts.Npgsql();
        db.UseShapeCache();
    }

    private static string ById(LibraryContext db, int id) => db.Authors.Where(a => a.Id == id).Select(a => a.Name).ToQueryString();

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void A_pipeline_uses_the_shape_cache_once_a_query_runs_again()
    {
        var context = typeof(ShapeActivationContext).FullName!;
        var misses = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == MicroDiagnosticNames.MeterName && instrument.Name == MicroDiagnosticNames.QueryCacheMisses)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var tagged = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            if (Equals(tagged.GetValueOrDefault("rarugitu.efmicro.context"), context) && Equals(tagged["rarugitu.efmicro.query.cache.kind"], "query_shape"))
            {
                Interlocked.Increment(ref misses);
            }
        });
        listener.Start();
        using var db = new ShapeActivationContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        string ById(int id) => db.Authors.Where(a => a.Id == id).Select(a => a.Name).ToQueryString();
        string OneOff(int id)
        {
            var a = Expression.Parameter(typeof(Author), "a");
            var predicate = Expression.Lambda<Func<Author, bool>>(Expression.Equal(Expression.Property(a, nameof(Author.Id)), Expression.Constant(id)), a);
            return db.Authors.Where(predicate).Select(x => x.Name).ToQueryString();
        }

        // Queries that never run again (a constant in each tree) don't look for, analyze or cache their shapes.
        for (var id = 0; id < 3; id++)
        {
            Assert.EndsWith($"WHERE \"a\".\"Id\" = {id}", OneOff(id));
        }

        Assert.Equal(0, db.ShapeCount());

        // The first reuse of a plan turns the shape cache on; a query's shape is cached at its next execution.
        Assert.Contains("-- @__id_0='1'", ById(1));
        Assert.Contains("-- @__id_0='2'", ById(2));
        Assert.Equal(0, db.ShapeCount());
        Assert.Equal(0, misses);

        Assert.Contains("-- @__id_0='3'", ById(3));
        Assert.Equal(1, db.ShapeCount());
        Assert.Equal(1, misses);

        var plans = db.PlanCount();
        Assert.Contains("-- @__id_0='4'", ById(4));
        Assert.Contains("-- @__id_0='5'", ById(5));
        Assert.Equal(1, db.ShapeCount());
        Assert.Equal(1, misses);
        Assert.Equal(plans, db.PlanCount());
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Captured_values_are_read_on_every_execution_of_a_cached_shape()
    {
        using var db = LibraryContexts.Npgsql();
        _ = ById(db, 0);
        var shapes = db.ShapeCount();
        var plans = db.PlanCount();

        for (var id = 1; id <= 5; id++)
        {
            Assert.Contains($"-- @__id_0='{id}'", ById(db, id));
        }

        Assert.Equal(shapes, db.ShapeCount());
        Assert.Equal(plans, db.PlanCount());
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Literal_constants_are_part_of_the_shape()
    {
        using var db = LibraryContexts.Npgsql();

        var one = db.Authors.Where(a => a.Id == 1).Select(a => a.Name).ToQueryString();
        var two = db.Authors.Where(a => a.Id == 2).Select(a => a.Name).ToQueryString();
        var oneAgain = db.Authors.Where(a => a.Id == 1).Select(a => a.Name).ToQueryString();

        Assert.EndsWith("WHERE \"a\".\"Id\" = 1", one);
        Assert.EndsWith("WHERE \"a\".\"Id\" = 2", two);
        Assert.Equal(one, oneAgain);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Skip_and_take_values_change_with_each_execution()
    {
        using var db = LibraryContexts.Npgsql();
        string Page(int skip, int take) => db.Authors.OrderBy(a => a.Id).Skip(skip).Take(take).Select(a => a.Id).ToQueryString();

        var first = Page(0, 10);
        var second = Page(20, 5);

        Assert.Contains("-- @__p_0='0'", first);
        Assert.Contains("-- @__p_1='10'", first);
        Assert.Contains("-- @__p_0='20'", second);
        Assert.Contains("-- @__p_1='5'", second);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Evaluated_expressions_and_nested_lambdas_see_new_values()
    {
        using var db = LibraryContexts.Npgsql();
        string Query(decimal price, string name)
            => db.Authors.Where(a => a.Name == name.ToUpperInvariant() && a.Books.Any(b => b.Price > price * 2)).Select(a => a.Id).ToQueryString();

        var first = Query(5m, "ann");
        var second = Query(7m, "bob");

        Assert.Contains("'ANN'", first);
        Assert.Contains("'10", first);
        Assert.Contains("'BOB'", second);
        Assert.Contains("'14", second);
        Assert.DoesNotContain("'ANN'", second);
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void Captured_enums_keep_their_parameter_type()
    {
        using var db = LibraryContexts.Npgsql();
        string Query(Genre genre) => db.Books.Where(b => b.Genre == genre).Select(b => b.Id).ToQueryString();

        var first = Query(Genre.Science);
        var second = Query(Genre.History);

        Assert.Contains($"-- @__genre_0='{(int)Genre.Science}'", first);
        Assert.Contains($"-- @__genre_0='{(int)Genre.History}'", second);
    }

    [Fact]
    [Trait("Requirement", "FLT-3")]
    public void Filter_values_come_from_the_executing_context()
    {
        using var one = LibraryContexts.Npgsql();
        using var two = LibraryContexts.Npgsql();
        one.TenantId = 11;
        two.TenantId = 22;
        var id = 3;

        var first = one.Books.Where(b => b.Id == id).Select(b => b.Id).ToQueryString();
        var second = two.Books.Where(b => b.Id == id).Select(b => b.Id).ToQueryString();

        Assert.Contains("='11'", first);
        Assert.Contains("='22'", second);
        Assert.DoesNotContain("='11'", second);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void A_captured_query_is_inlined_whatever_it_holds()
    {
        using var db = LibraryContexts.Npgsql();
        string Query(IQueryable<Book> books) => db.Authors.Where(a => books.Any(b => b.AuthorId == a.Id)).Select(a => a.Id).ToQueryString();

        var all = Query(db.Books);
        var allAgain = Query(db.Set<Book>()); // another set object (a set of another instance is rejected, A-5)
        var cheap = Query(db.Books.Where(b => b.Price < 10m));
        var cheaper = Query(db.Books.Where(b => b.Price < 5m));
        var allLast = Query(db.Books);

        Assert.Equal(all, allAgain);
        Assert.Equal(all, allLast);
        Assert.DoesNotContain("10", all);
        Assert.Contains("-- @__0='10'", cheap);
        Assert.Contains("\"Price\" < @__0", cheap);
        Assert.Contains("-- @__0='5'", cheaper);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void A_captured_query_with_captured_values_reads_them_every_time()
    {
        using var db = LibraryContexts.Npgsql();
        string Query(decimal max)
        {
            var books = db.Books.Where(b => b.Price < max);
            return db.Authors.Where(a => books.Any(b => b.AuthorId == a.Id)).Select(a => a.Id).ToQueryString();
        }

        Assert.Contains("-- @__max_0='10'", Query(10m));
        Assert.Contains("-- @__max_0='20'", Query(20m));
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Different_captured_members_are_different_shapes()
    {
        using var db = LibraryContexts.Npgsql();
        var holder = new { Low = 1, High = 9 };

        var low = db.Authors.Where(a => a.Id == holder.Low).Select(a => a.Id).ToQueryString();
        var high = db.Authors.Where(a => a.Id == holder.High).Select(a => a.Id).ToQueryString();

        Assert.Contains("-- @__Low_0='1'", low);
        Assert.Contains("-- @__High_0='9'", high);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Concurrent_executions_of_one_shape_keep_their_own_values()
    {
        using var db = LibraryContexts.Npgsql();
        _ = ById(db, 0);

        Parallel.For(0, 2_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            using var context = LibraryContexts.Npgsql();
            Assert.Contains($"-- @__id_0='{i}'", ById(context, i));
        });
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void A_query_built_while_evaluating_a_parameter_does_not_disturb_the_outer_one()
    {
        using var db = LibraryContexts.Npgsql();
        Func<int, string> nested = id => ById(db, id);
        string Outer(int id) => db.Authors.Where(a => a.Name == nested(id + 100)).Select(a => a.Id).ToQueryString();

        var first = Outer(1);
        var second = Outer(2);

        Assert.Contains("@__id_0='101'", first);
        Assert.Contains("@__id_0='102'", second);
    }

    [Fact]
    public void Parameter_values_keep_their_order_and_add_runtime_values()
    {
        var names = new[] { "__a_0", "__b_1", "__Tenant_2" };
        var values = new ParameterValues(names, new object?[3], 0);
        var built = new ParameterValues(names, ["x", 2, null], 2);

        built.Set("__Tenant_2", 7);
        built.Set(new string("__a_0".AsSpan()), "y");
        built.Set("__extra", true);

        Assert.Empty(values);
        Assert.Equal(["__a_0", "__b_1", "__Tenant_2", "__extra"], built.Keys);
        Assert.Equal(["y", 2, 7, true], built.Values);
        Assert.Equal(7, built["__Tenant_2"]);
        Assert.True(built.TryGetValue(new string("__b_1".AsSpan()), out var b) && Equals(b, 2));
        Assert.False(built.ContainsKey("__missing"));
        Assert.Throws<KeyNotFoundException>(() => built["__missing"]);
        Assert.Equal(["__a_0", "__b_1", "__Tenant_2"], names);
    }

    [Fact]
    public void Parameter_values_copied_from_a_dictionary_grow_when_needed()
    {
        var values = ParameterValues.From(new Dictionary<string, object?> { ["__a_0"] = 1 }, 1);

        values.Set("__r_1", 2);
        values.Set("__r_2", 3);

        Assert.Equal(3, values.Count);
        Assert.Equal([1, 2, 3], values.Values);
    }
}
