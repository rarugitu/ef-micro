using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Building;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.Infrastructure;

/// <summary>
/// The immutable, thread-safe services shared by every instance of a context type (ARCHITECTURE.md §5): the model, the
/// provider and the pipelines (with the query plan cache). Built once per (context type, provider kind, naming
/// convention) and cached for the process lifetime.
/// </summary>
internal sealed class ContextServices
{
    private static readonly ConcurrentDictionary<CacheKey, Lazy<ContextServices>> Cache = new();

    private ContextServices(IModel model, DatabaseProvider provider)
    {
        Model = model;
        Provider = provider;
        var queryPipeline = new QueryPipeline(this);
        QueryPipeline = queryPipeline;
        UpdatePipeline = new UpdatePipeline(this);
    }

    public IModel Model { get; }

    /// <summary>
    /// The provider used for model building and translation (the first options seen for this key). Connection details
    /// always come from the instance's own options.
    /// </summary>
    public DatabaseProvider Provider { get; }

    public IQueryPipeline QueryPipeline { get; }

    public IUpdatePipeline UpdatePipeline { get; }

    /// <summary>Gets or builds the services for <paramref name="context"/>'s type.</summary>
    public static ContextServices GetOrCreate(MicroContext context, MicroContextOptions options)
    {
        var provider = options.Provider!;
        var key = new CacheKey(context.GetType(), provider.ServiceCacheKey, options.NamingConvention);
        var lazy = Cache.GetOrAdd(key, _ => new Lazy<ContextServices>(() => Build(context, options), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return lazy.Value;
        }
        catch
        {
            // Do not cache failures: a fixed configuration must be able to build the model on the next attempt.
            Cache.TryRemove(new KeyValuePair<CacheKey, Lazy<ContextServices>>(key, lazy));
            throw;
        }
    }

    private static ContextServices Build(MicroContext context, MicroContextOptions options)
    {
        var provider = options.Provider!;
        var contextType = context.GetType();
        var model = new Model(provider.TypeMappings, contextType.Name)
        {
            NamingConvention = options.NamingConvention,
            DefaultSchema = provider.DefaultSchema,
        };

        DiscoverSets(contextType, model);

        context.ConfigureConventionsInternal(new ModelConfigurationBuilder(model));

        var modelBuilder = new ModelBuilder(model);
        GeneratedCodeRegistry.FindContext(contextType)?.ApplyConfigurations(modelBuilder);
        context.OnModelCreatingInternal(modelBuilder);

        ModelFinalizer.FinalizeModel(model, provider, context);
        return new ContextServices(model, provider);
    }

    /// <summary>Adds an entity type for every <c>MicroSet&lt;T&gt;</c> property; the property name becomes the default table name.</summary>
    private static void DiscoverSets([DynamicallyAccessedMembers(DynamicTypes.Context)] Type contextType, Model model)
    {
        if (GeneratedCodeRegistry.FindContext(contextType) is { } generated)
        {
            foreach (var set in generated.Sets)
            {
                model.GetOrAddEntityType(set.EntityType, set.PropertyName);
            }

            return;
        }

        foreach (var property in SetProperties(contextType))
        {
            model.GetOrAddEntityType(TypeDiscovery.ResolveMapped(property.PropertyType.GetGenericArguments()[0]), property.Name);
        }
    }

    internal static IEnumerable<PropertyInfo> SetProperties([DynamicallyAccessedMembers(DynamicTypes.Context)] Type contextType)
    {
        foreach (var property in contextType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (property.PropertyType.IsGenericType
                && property.PropertyType.GetGenericTypeDefinition() == typeof(MicroSet<>)
                && property.GetIndexParameters().Length == 0)
            {
                yield return property;
            }
        }
    }

    private readonly record struct CacheKey(Type ContextType, object ProviderKey, NamingConvention NamingConvention);
}
