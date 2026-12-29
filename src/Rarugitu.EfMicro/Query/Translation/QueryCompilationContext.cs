using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// A parameter whose value is computed per execution rather than extracted from the query: values of global query
/// filters taken from the executing context (FLT-3), and values derived from other parameters (LIKE patterns, members
/// of complex or entity parameters).
/// </summary>
internal sealed class RuntimeParameter(string name, Func<MicroContext, IReadOnlyDictionary<string, object?>, object?> compute)
{
    public string Name { get; } = name;

    public Func<MicroContext, IReadOnlyDictionary<string, object?>, object?> Compute { get; } = compute;
}

/// <summary>State shared by the translators while compiling one query.</summary>
internal sealed class QueryCompilationContext(ContextServices services)
{
    private readonly HashSet<string> _usedAliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<IQueryFilter, LambdaExpression> _filters = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IQueryFilter> _filtersInProgress = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _filterNamesInQuery = new(StringComparer.Ordinal);
    private int _filterParameterCount;
    private int _constantParameterCount;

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

    /// <summary>Set by <c>AllowClientEvaluation()</c> (QRY-8).</summary>
    public bool AllowClientEvaluation { get; set; }

    /// <summary>Literal <c>TagWith</c> texts, rendered into the plan's SQL.</summary>
    public List<string> Tags { get; } = [];

    /// <summary>
    /// The parameters holding <c>TagWith</c> texts, in call order (A-2): the extractor turns each tag into a value, so a
    /// tag does not make a new plan; the plan renders the comments per execution (<c>TagPrefix</c>).
    /// </summary>
    public List<string> TagParameters { get; } = [];

    /// <summary>Parameters computed per execution, by name.</summary>
    public Dictionary<string, RuntimeParameter> RuntimeParameters { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Keeps <paramref name="name"/> from being generated as an alias, because SQL already uses it for a table (compared
    /// without case, as SQL Server usually compares identifiers).
    /// </summary>
    public void ReserveTableAlias(string name) => _usedAliases.Add(name);

    /// <summary>Creates a unique table alias from the first letter of the entity type name, like EF (<c>c</c>, <c>c0</c>, ...).</summary>
    public string CreateTableAlias(string name)
    {
        var baseAlias = name.Length == 0 || !char.IsAsciiLetter(name[0]) ? "t" : char.ToLowerInvariant(name[0]).ToString();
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
    {
        foreach (var filter in entityType.QueryFilters)
        {
            if (filter.Name is not null)
            {
                _filterNamesInQuery.Add(filter.Name);
            }
        }

        return IgnoreAllQueryFilters
            ? []
            : entityType.QueryFilters.Where(f => f.Name is null || !IgnoredQueryFilters.Contains(f.Name));
    }

    /// <summary>
    /// After translation: every name passed to <c>IgnoreQueryFilters(names)</c> must be the name of a filter of an
    /// entity type in the query (a typo would otherwise silently keep the filter).
    /// </summary>
    public void ValidateIgnoredQueryFilters()
    {
        var unknown = IgnoredQueryFilters.Where(n => !_filterNamesInQuery.Contains(n)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count == 0)
        {
            return;
        }

        var known = _filterNamesInQuery.Count == 0
            ? "The entity types in this query have no named query filters."
            : $"The named filters of the entity types in this query are: {string.Join(", ", _filterNamesInQuery.Order(StringComparer.Ordinal).Select(n => $"'{n}'"))}.";
        throw new InvalidOperationException(
            $"EF Micro: IgnoreQueryFilters names the query filter{(unknown.Count == 1 ? "" : "s")} {string.Join(", ", unknown.Select(n => $"'{n}'"))}, "
            + $"but no entity type in this query has a filter with {(unknown.Count == 1 ? "that name" : "those names")}. {known}");
    }

    /// <summary>
    /// Registers a parameter holding the value of a constant, or the values of a list of constants (S-5): <c>__0</c>,
    /// <c>__1</c>, ... Other parameter names start with <c>__</c> and a letter or underscore (<c>__name_N</c>,
    /// <c>__ef_filter_name_N</c>, and names derived from them such as list elements <c>__ids_0_3</c>), so these names, and
    /// the element names derived from them (<c>__0_3</c>), never collide with them.
    /// </summary>
    public SqlParameterExpression AddConstantParameter(object value, Type type, TypeMapping? typeMapping)
    {
        var name = "__" + _constantParameterCount++.ToString(System.Globalization.CultureInfo.InvariantCulture);
        RuntimeParameters.TryAdd(name, new RuntimeParameter(name, (_, _) => value));
        return new SqlParameterExpression(name, type, typeMapping, isNullable: false);
    }

    /// <summary>Registers a runtime parameter (once per name) and returns its SQL parameter.</summary>
    public SqlParameterExpression AddRuntimeParameter(string name, Type type, Func<MicroContext, IReadOnlyDictionary<string, object?>, object?> compute, bool isNullable = true)
    {
        RuntimeParameters.TryAdd(name, new RuntimeParameter(name, compute));
        return SqlFactory.Parameter(name, type, null, isNullable);
    }

    /// <summary>
    /// The filter lambda with every value it captures (the context that built the model, closures) turned into runtime
    /// parameters evaluated against the executing context (FLT-3). Cached per compilation so one filter used twice shares
    /// its parameters.
    /// </summary>
    public LambdaExpression GetParameterizedFilter(IQueryFilter filter)
    {
        if (!_filters.TryGetValue(filter, out var lambda))
        {
            lambda = FilterParameterizer.Parameterize(filter.Filter, this, () => _filterParameterCount++);
            _filters[filter] = lambda;
        }

        return lambda;
    }

    /// <summary>
    /// Guards against a filter that ends up filtering its own rows (through a navigation, a query of its entity type, or
    /// another entity type's filter): <see langword="false"/> when <paramref name="filter"/> is being translated already.
    /// Per filter, not per entity type, so the entity type's other filters (the tenant's) still apply inside it. The
    /// nesting is finite, because each level adds a filter.
    /// </summary>
    public bool TryEnterFilter(IQueryFilter filter)
    {
        if (_filtersInProgress.Add(filter))
        {
            return true;
        }

        FiltersLeftOut++;
        return false;
    }

    /// <summary>How often <see cref="TryEnterFilter"/> left out a filter so far.</summary>
    public int FiltersLeftOut { get; private set; }

    public void ExitFilter(IQueryFilter filter) => _filtersInProgress.Remove(filter);
}
