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

    private ContextServices(IModel model, DatabaseProvider provider, string contextName)
    {
        Model = model;
        Provider = provider;
        ContextName = contextName;
        var queryPipeline = new QueryPipeline(this);
        QueryPipeline = queryPipeline;
        UpdatePipeline = new UpdatePipeline(this);
    }

    public IModel Model { get; }

    /// <summary>The full name of the context type (diagnostics).</summary>
    public string ContextName { get; }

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
        GeneratedCodeRegistry.ApplyConfigurations(contextType, modelBuilder);
        context.OnModelCreatingInternal(modelBuilder);

        ModelFinalizer.FinalizeModel(model, provider, context);
        return new ContextServices(model, provider, contextType.FullName ?? contextType.Name);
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

    /// <summary>
    /// The <c>MicroSet&lt;T&gt;</c> properties of a context type and its base context types, private ones included
    /// (M-4: a private set on a base context is mapped, as with the generator). A redeclared name counts once (the most
    /// derived declaration).
    /// </summary>
    internal static IEnumerable<PropertyInfo> SetProperties([DynamicallyAccessedMembers(DynamicTypes.Context)] Type contextType)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var type = contextType; type != typeof(MicroContext) && type != typeof(object); type = AssumeContext(type.BaseType!))
        {
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (property.GetIndexParameters().Length == 0 && names.Add(property.Name)
                    && property.PropertyType.IsGenericType
                    && property.PropertyType.GetGenericTypeDefinition() == typeof(MicroSet<>))
                {
                    yield return property;
                }
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2068", Justification = "Every type deriving from MicroContext inherits its class-level DynamicallyAccessedMembers annotation.")]
    [return: DynamicallyAccessedMembers(DynamicTypes.Context)]
    private static Type AssumeContext(Type type) => type;

    private readonly record struct CacheKey(Type ContextType, object ProviderKey, NamingConvention NamingConvention);
}
