using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>State shared by the translators while compiling one query.</summary>
internal sealed class QueryCompilationContext(ContextServices services)
{
    private readonly HashSet<string> _usedAliases = new(StringComparer.Ordinal);

    public ContextServices Services { get; } = services;

    public IModel Model => Services.Model;

    public DatabaseProvider Provider => Services.Provider;

    public SqlExpressionFactory SqlFactory => Services.Provider.SqlExpressionFactory;

    /// <summary>Set by <c>IgnoreQueryFilters()</c>.</summary>
    public bool IgnoreAllQueryFilters { get; set; }

    /// <summary>Set by <c>IgnoreQueryFilters(names)</c>.</summary>
    public HashSet<string> IgnoredQueryFilters { get; } = new(StringComparer.Ordinal);

    /// <summary>Set by <c>AsSplitQuery()</c>/<c>AsSingleQuery()</c>; <see langword="null"/> means the default (single).</summary>
    public bool? SplitQuery { get; set; }

    public List<string> Tags { get; } = [];

    /// <summary>Creates a unique table alias from the first letter of the entity type name, like EF (<c>c</c>, <c>c0</c>, ...).</summary>
    public string CreateTableAlias(string name)
    {
        var baseAlias = name.Length == 0 ? "t" : char.ToLowerInvariant(name[0]).ToString();
        var alias = baseAlias;
        var counter = 0;
        while (!_usedAliases.Add(alias))
        {
            alias = baseAlias + counter++;
        }

        return alias;
    }

    /// <summary>The query filters that apply to <paramref name="entityType"/> after IgnoreQueryFilters.</summary>
    public IEnumerable<IQueryFilter> ActiveFilters(IEntityType entityType)
        => IgnoreAllQueryFilters
            ? []
            : entityType.QueryFilters.Where(f => f.Name is null || !IgnoredQueryFilters.Contains(f.Name));
}
