using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// An entry of a bounded query cache (A-2). <see cref="Touch"/> sets the entry's reference bit, which gives it a second
/// chance when <see cref="ClockRing{T}"/> looks for an entry to evict.
/// </summary>
internal abstract class CacheEntry
{
    private volatile bool _referenced;

    /// <summary>Whether the entry was used since the clock hand last passed it.</summary>
    public bool Referenced
    {
        get => _referenced;
        set => _referenced = value;
    }

    /// <summary>Marks the entry as used. Cheap on the hot path: it writes only when the bit is not already set.</summary>
    public void Touch()
    {
        if (!_referenced)
        {
            _referenced = true;
        }
    }
}

/// <summary>
/// Second-chance ("clock") eviction for the query caches (A-2): an approximation of least-recently-used eviction whose
/// hits only set a bit (<see cref="CacheEntry.Touch"/>), without locks or reordering. Adding to a full ring sweeps the
/// hand over the entries, clearing reference bits, and replaces the first entry not used since the previous sweep. New
/// entries start unreferenced, so a burst of one-off queries replaces other one-off queries before the queries in use.
/// Not thread-safe: the owning cache calls <see cref="Add"/> under its lock.
/// </summary>
internal sealed class ClockRing<T>
    where T : CacheEntry
{
    private T[] _items = new T[16];
    private int _count;
    private int _hand;

    public int Count => _count;

    /// <summary>
    /// Adds <paramref name="item"/>. When the ring already holds <paramref name="capacity"/> entries, the item replaces an
    /// entry, which is returned so that the cache can forget it; otherwise returns <see langword="null"/>.
    /// </summary>
    public T? Add(T item, int capacity)
    {
        if (_count < capacity)
        {
            if (_count == _items.Length)
            {
                Array.Resize(ref _items, (int)Math.Min((long)_items.Length * 2, capacity));
            }

            _items[_count++] = item;
            return null;
        }

        while (true)
        {
            if (_hand >= _count)
            {
                _hand = 0;
            }

            var candidate = _items[_hand];
            if (candidate.Referenced)
            {
                candidate.Referenced = false;
                _hand++;
                continue;
            }

            _items[_hand++] = item;
            return candidate;
        }
    }
}

/// <summary>A bounded query cache observed by the <c>rarugitu.efmicro.query.cache.*</c> metrics (A-2).</summary>
internal interface IObservedQueryCache
{
    /// <summary>The cache, as the <c>rarugitu.efmicro.query.cache.kind</c> metric tag: <c>query_plan</c>, <c>query_shape</c> or <c>write_plan</c>.</summary>
    string Kind { get; }

    /// <summary>The context type whose queries the cache holds.</summary>
    string ContextName { get; }

    /// <summary>The OpenTelemetry <c>db.system.name</c> of the provider.</summary>
    string DbSystemName { get; }

    /// <summary>The number of entries.</summary>
    int Count { get; }
}

/// <summary>What a bounded query cache reports: its identity for metrics, and its one-time "cache full" warning.</summary>
internal sealed class QueryCacheInfo(string kind, string description, string contextName, string dbSystemName)
{
    /// <summary>For tests and caches created outside a pipeline.</summary>
    public static QueryCacheInfo Unnamed(string kind) => new(kind, kind.Replace('_', ' '), "?", MicroTelemetry.DbSystemName(null));

    public string Kind { get; } = kind;

    /// <summary>The cache as named in the warning, e.g. "query plan".</summary>
    public string Description { get; } = description;

    public string ContextName { get; } = contextName;

    public string DbSystemName { get; } = dbSystemName;

    /// <summary>The loggers that logged the warning: once per cache and logger factory.</summary>
    private ConditionalWeakTable<object, object> WarnedLoggers => field ?? Interlocked.CompareExchange(ref field, new(), null) ?? field;

    /// <summary>Logs that the cache reached its capacity and evicts entries (once per cache and logger factory).</summary>
    public void WarnFull(MicroLogger? logger, int capacity) => logger?.QueryCacheFullWarning(Description, ContextName, capacity, WarnedLoggers);
}
