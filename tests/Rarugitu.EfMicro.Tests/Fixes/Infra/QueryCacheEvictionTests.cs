using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Linq.Expressions;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

// One context type per test: each type has its own pipeline (and caches), so tests running in parallel do not share them.
public sealed class InfraEvictionContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraHotShapeContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraWarningContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraTagContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraMetricsContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraConcurrentContext(MicroContextOptions options) : LibraryContext(options);

/// <summary>
/// A-2: the plan and shape caches evict their least recently used entries beyond their capacity (they used to stop
/// caching), log a warning once, report their size and misses as metrics, and do not grow with dynamic TagWith texts.
/// </summary>
public sealed class QueryCacheEvictionTests
{
    private static QueryPipeline Pipeline(MicroContext db) => (QueryPipeline)db.Services.QueryPipeline;

    private static TContext Create<TContext>(Func<MicroContextOptions, TContext> create, int capacity, ILoggerFactory? loggers = null)
        where TContext : MicroContext
    {
        var builder = new MicroContextOptionsBuilder().UseNpgsql("Host=unused");
        if (loggers is not null)
        {
            builder.UseLoggerFactory(loggers);
        }

        var db = create(builder.Options);
        Pipeline(db).CreateCaches(capacity);
        return db;
    }

    /// <summary><c>a => a.Id == value</c> with the value as a constant node, as dynamic query builders write it: one shape per value.</summary>
    private static Expression<Func<Author, bool>> IdIs(int value)
    {
        var a = Expression.Parameter(typeof(Author), "a");
        return Expression.Lambda<Func<Author, bool>>(Expression.Equal(Expression.Property(a, nameof(Author.Id)), Expression.Constant(value)), a);
    }

    private static string DynamicQuery(LibraryContext db, int value) => db.Authors.Where(IdIs(value)).Select(a => a.Name).ToQueryString();

    [Fact]
    public void Plan_cache_gives_used_entries_a_second_chance()
    {
        var cache = new PlanCache<object>(capacity: 4);
        var compiled = new List<int>();
        object Compile(Expression key)
        {
            compiled.Add((int)((ConstantExpression)key).Value!);
            return new object();
        }

        var plans = Enumerable.Range(0, 4).Select(i => cache.GetOrAdd(Expression.Constant(i), Compile)).ToList();
        Assert.Same(plans[0], cache.GetOrAdd(Expression.Constant(0), Compile));
        Assert.Same(plans[1], cache.GetOrAdd(Expression.Constant(1), Compile));

        // Full: 0 and 1 were used since they were added, 2 was not and makes room for 4.
        _ = cache.GetOrAdd(Expression.Constant(4), Compile);

        Assert.Equal(4, cache.Count);
        Assert.Same(plans[0], cache.GetOrAdd(Expression.Constant(0), Compile));
        Assert.Same(plans[1], cache.GetOrAdd(Expression.Constant(1), Compile));
        Assert.Same(plans[3], cache.GetOrAdd(Expression.Constant(3), Compile));
        Assert.Equal([0, 1, 2, 3, 4], compiled);

        Assert.NotSame(plans[2], cache.GetOrAdd(Expression.Constant(2), Compile));
        Assert.Equal([0, 1, 2, 3, 4, 2], compiled);
        Assert.Equal(4, cache.Count);
    }

    [Fact]
    public void Queries_beyond_the_capacity_are_evicted_and_compiled_again_correctly()
    {
        using var db = Create(o => new InfraEvictionContext(o), capacity: 8);
        var pipeline = Pipeline(db);

        for (var i = 0; i < 40; i++)
        {
            Assert.EndsWith($"WHERE \"a\".\"Id\" = {i}", DynamicQuery(db, i));
            Assert.InRange(pipeline.CachedShapeCount, 1, 8);
            Assert.InRange(pipeline.CachedPlanCount, 1, 8);
        }

        // Evicted long ago: compiled again, with the right SQL.
        var compiled = pipeline.CompiledPlanCount;
        for (var i = 0; i < 5; i++)
        {
            Assert.EndsWith($"WHERE \"a\".\"Id\" = {i}", DynamicQuery(db, i));
        }

        Assert.Equal(compiled + 5, pipeline.CompiledPlanCount);
        Assert.Equal(8, pipeline.CachedShapeCount);
        Assert.Equal(8, pipeline.CachedPlanCount);
    }

    [Fact]
    public void A_query_in_use_stays_cached_while_one_off_queries_come_and_go()
    {
        using var db = Create(o => new InfraHotShapeContext(o), capacity: 8);
        var pipeline = Pipeline(db);
        string Hot(string name) => db.Authors.Where(a => a.Name == name).Select(a => a.Id).ToQueryString();

        _ = Hot("first");
        var compiled = pipeline.CompiledPlanCount;
        for (var i = 0; i < 50; i++)
        {
            Assert.Contains($"'name {i}'", Hot($"name {i}"));
            Assert.EndsWith($"= {i}", DynamicQuery(db, i));
        }

        // Only the 50 one-off queries were compiled; the query in use was never evicted.
        Assert.Equal(compiled + 50, pipeline.CompiledPlanCount);
    }

    [Fact]
    public void Concurrent_queries_with_evictions_get_their_own_sql()
    {
        using var db = Create(o => new InfraConcurrentContext(o), capacity: 8);

        Parallel.For(0, 4000, new ParallelOptions { MaxDegreeOfParallelism = 16 }, n =>
        {
            var value = n % 24;
            Assert.EndsWith($"WHERE \"a\".\"Id\" = {value}", DynamicQuery(db, value));
            var name = $"n{n}";
            Assert.Contains($"'{name}'", db.Authors.Where(a => a.Name == name).Select(a => a.Id).ToQueryString());
        });

        Assert.InRange(Pipeline(db).CachedShapeCount, 1, 8);
        Assert.InRange(Pipeline(db).CachedPlanCount, 1, 8);
    }

    [Fact]
    public void The_cache_full_warning_is_logged_once()
    {
        var logs = new CapturingLogs();
        using var loggers = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        using var db = Create(o => new InfraWarningContext(o), capacity: 4, loggers);

        for (var i = 0; i < 4; i++)
        {
            _ = DynamicQuery(db, i);
        }

        Assert.Empty(logs.Warnings);

        for (var i = 4; i < 30; i++)
        {
            _ = DynamicQuery(db, i);
        }

        // One warning per cache that reached its capacity: the query plan cache and the shape cache in front of it.
        var warnings = logs.Warnings.ToList();
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(MicroEventId.QueryCacheFullWarning, w.EventId));
        Assert.Contains(warnings, w => w.Message.StartsWith($"The query plan cache of '{typeof(InfraWarningContext).FullName}' reached its limit of 4 entries", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Message.StartsWith("The query shape cache of", StringComparison.Ordinal));
        Assert.All(warnings, w => Assert.Contains("Expression.Constant", w.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Dynamic_tags_do_not_grow_the_caches()
    {
        using var db = Create(o => new InfraTagContext(o), capacity: 1000);
        var pipeline = Pipeline(db);
        var id = 7;

        for (var i = 0; i < 20; i++)
        {
            var sql = db.Authors.TagWith($"request {i}").TagWith($"user {i % 3}").Where(a => a.Id == id).Select(a => a.Name).ToQueryString();
            Assert.Equal(
                $"-- @__id_0='7'\n\n-- request {i}\n-- user {i % 3}\n\nSELECT \"a\".\"Name\"\nFROM \"Authors\" AS \"a\"\nWHERE \"a\".\"Id\" = @__id_0",
                sql);

            var delete = db.Books.TagWith($"purge {i}").Where(b => b.Id == id).DeleteSql();
            Assert.Contains($"\n\n-- purge {i}\n\nDELETE FROM \"Books\"", delete);
        }

        Assert.Equal(1, pipeline.CachedShapeCount);
        Assert.Equal(1, pipeline.CachedPlanCount);
        Assert.Equal(1, pipeline.CompiledPlanCount);
        Assert.Equal(1, pipeline.CachedWritePlanCount);
    }

    [Fact]
    public void Tags_still_render_line_breaks_and_comment_markers_safely()
    {
        using var db = Create(o => new InfraTagContext(o), capacity: 1000);

        var first = db.Authors.TagWith("a\r\nb */ c").Select(a => a.Id).ToQueryString();
        var second = db.Authors.TagWith("x\u2028y").Select(a => a.Id).ToQueryString();

        Assert.StartsWith("-- a\n-- b * / c\n\nSELECT", first);
        Assert.StartsWith("-- x\n-- y\n\nSELECT", second);
    }

    [Fact]
    public void Cache_size_and_misses_are_reported_as_metrics()
    {
        var context = typeof(InfraMetricsContext).FullName!;
        var misses = new ConcurrentQueue<string>();
        var entries = new ConcurrentDictionary<string, long>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == MicroDiagnosticNames.MeterName
                    && instrument.Name is MicroDiagnosticNames.QueryCacheMisses or MicroDiagnosticNames.QueryCacheEntries)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var tagged = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            if (!Equals(tagged.GetValueOrDefault("rarugitu.efmicro.context"), context))
            {
                return;
            }

            Assert.Equal("postgresql", tagged["db.system.name"]);
            var kind = (string)tagged["rarugitu.efmicro.query.cache.kind"]!;
            if (instrument.Name == MicroDiagnosticNames.QueryCacheMisses)
            {
                misses.Enqueue(kind);
            }
            else
            {
                entries[kind] = value;
            }
        });
        listener.Start();
        using var db = Create(o => new InfraMetricsContext(o), capacity: 1000);
        var id = 1;

        _ = db.Authors.Where(a => a.Id == id).Select(a => a.Name).ToQueryString();
        _ = db.Authors.Where(a => a.Id == id).Select(a => a.Name).ToQueryString();
        _ = db.Books.Where(b => b.Id == id).DeleteSql();
        listener.RecordObservableInstruments();

        Assert.Equal(["query_shape", "query_plan", "write_plan"], misses);
        Assert.Equal(1, entries["query_shape"]);
        Assert.Equal(1, entries["query_plan"]);
        Assert.Equal(1, entries["write_plan"]);
    }

    private sealed class CapturingLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<(EventId EventId, LogLevel Level, string Message)> _messages = new();

        public IEnumerable<(EventId EventId, string Message)> Warnings
            => _messages.Where(m => m.Level == LogLevel.Warning).Select(m => (m.EventId, m.Message));

        public ILogger CreateLogger(string categoryName) => new Logger(_messages);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<(EventId, LogLevel, string)> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
                => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => messages.Enqueue((eventId, logLevel, formatter(state, exception)));
        }
    }
}
