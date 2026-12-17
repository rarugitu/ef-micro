using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro;

/// <summary>
/// A unit of database access (CTX-1). Unlike EF Core's <c>DbContext</c> it tracks nothing: every query reads straight
/// from the database and every write is sent immediately. Creating an instance is cheap (CTX-3); the model and the query
/// plan cache are shared by all instances of the same type.
/// </summary>
/// <remarks>
/// Instance members are thin facades over internal services: <see cref="IQueryPipeline"/>, <c>IUpdatePipeline</c> and
/// <see cref="IConnectionManager"/> (ARCHITECTURE.md §4).
/// </remarks>
[DynamicallyAccessedMembers(DynamicTypes.Context)]
public abstract class MicroContext : IDisposable, IAsyncDisposable
{
    private static readonly ConcurrentDictionary<Type, SetInitializer[]> SetInitializers = new();

    private readonly MicroContextOptions? _suppliedOptions;
    private MicroContextOptions? _options;
    private ContextServices? _services;
    private ConnectionManager? _connections;
    private MicroQueryProvider? _queryProvider;
    private bool _disposed;

    /// <summary>Creates a context with options built by DI or by hand.</summary>
    /// <exception cref="InvalidOperationException">
    /// The options were built for another context type (<see cref="MicroContextOptions{TContext}"/> of a context this one
    /// does not derive from). With several contexts registered, the non-generic <see cref="MicroContextOptions"/> resolves
    /// to the first registration's options, so each context's constructor must take <c>MicroContextOptions&lt;TContext&gt;</c>.
    /// </exception>
    protected MicroContext(MicroContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.ContextType.IsAssignableFrom(GetType()))
        {
            throw new InvalidOperationException(
                $"EF Micro: the options passed to the '{GetType().Name}' constructor were built for '{options.ContextType.Name}'. "
                + $"When several contexts are registered, give each context a constructor that takes MicroContextOptions<{GetType().Name}> instead of the non-generic MicroContextOptions.");
        }

        _suppliedOptions = options;
        InitializeSets();
    }

    /// <summary>Creates a context that must configure a provider in <see cref="OnConfiguring"/>.</summary>
    protected MicroContext()
    {
        InitializeSets();
    }

    /// <summary>The model for this context type (built on first use and shared).</summary>
    public IModel Model => Services.Model;

    /// <summary>
    /// The transaction every operation uses, if any: the one started with <see cref="BeginTransactionAsync(CancellationToken)"/>, or a
    /// wrapper of the external transaction passed to <see cref="UseTransaction"/> (committing or rolling back the wrapper
    /// acts on the external transaction; disposing it only stops the context from using it).
    /// </summary>
    public MicroTransaction? CurrentTransaction => _connections?.CurrentTransaction;

    internal MicroContextOptions Options => _options ??= ResolveOptions();

    internal ContextServices Services => _services ??= ContextServices.GetOrCreate(this, Options);

    internal IConnectionManager Connections => _connections ??= new ConnectionManager(this);

    internal MicroQueryProvider QueryProvider => _queryProvider ??= new MicroQueryProvider(this);

    /// <summary>Configures options when the context is created without them, or adds to the supplied ones (CTX-2).</summary>
    protected virtual void OnConfiguring(MicroContextOptionsBuilder optionsBuilder)
    {
    }

    /// <summary>Configures the model with the Fluent API (MAP-3). Runs once per context type.</summary>
    protected virtual void OnModelCreating(ModelBuilder modelBuilder)
    {
    }

    /// <summary>Configures model-wide conventions such as value converters for every property of a type (VAL-4).</summary>
    protected virtual void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    /// <summary>Returns a set for <typeparamref name="TEntity"/> (a lightweight, stateless query root).</summary>
    public MicroSet<TEntity> Set<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TEntity>()
        where TEntity : class
    {
        CheckDisposed();
        return new MicroSet<TEntity>(this);
    }

    /// <summary>
    /// Starts a transaction with the database's default isolation level; every operation on this context uses it until it
    /// ends (TX-2).
    /// </summary>
    public Task<MicroTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => Connections.BeginTransactionAsync(IsolationLevel.Unspecified, cancellationToken);

    /// <summary>
    /// Starts a transaction with the given isolation level; every operation on this context uses it until it ends (TX-2).
    /// </summary>
    public Task<MicroTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken = default)
        => Connections.BeginTransactionAsync(isolationLevel, cancellationToken);

    /// <summary>
    /// Uses an external ADO.NET transaction (and its connection) for every operation, and exposes it as
    /// <see cref="CurrentTransaction"/>; <see langword="null"/> stops (TX-4). The caller keeps owning the transaction:
    /// disposing the context does not roll it back or dispose it.
    /// </summary>
    public MicroContext UseTransaction(DbTransaction? transaction)
    {
        Connections.UseTransaction(transaction);
        return this;
    }

    /// <summary>
    /// Disposes the context and rolls back a transaction it started that was not committed. When an operation still runs
    /// in that transaction (or a query in it is still being enumerated), this throws <see cref="InvalidOperationException"/>
    /// instead of using the busy connection; the transaction is rolled back when that operation ends (TX-3).
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        GC.SuppressFinalize(this);
        _connections?.CurrentTransaction?.Dispose();
    }

    /// <inheritdoc cref="Dispose"/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        GC.SuppressFinalize(this);
        if (_connections?.CurrentTransaction is { } transaction)
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal void CheckDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(GetType().Name, "EF Micro: the context instance has been disposed.");
        }
    }

    internal void OnModelCreatingInternal(ModelBuilder modelBuilder) => OnModelCreating(modelBuilder);

    internal void ConfigureConventionsInternal(ModelConfigurationBuilder configurationBuilder) => ConfigureConventions(configurationBuilder);

    private MicroContextOptions ResolveOptions()
    {
        CheckDisposed();
        var builder = new MicroContextOptionsBuilder(_suppliedOptions ?? new MicroContextOptions());
        OnConfiguring(builder);
        var options = builder.Options;
        if (options.Provider is null)
        {
            throw new InvalidOperationException(
                $"EF Micro: no database provider is configured for '{GetType().Name}'. Call UseSqlServer(...) or UseNpgsql(...) in OnConfiguring, "
                + "pass configured MicroContextOptions to the constructor, or register the context with services.AddMicroContext<T>(o => o.UseNpgsql(...)).");
        }

        return options;
    }

    // ------------------------------------------------------------------ MicroSet properties

    private void InitializeSets()
    {
        var type = GetType();
        if (GeneratedCodeRegistry.FindContext(type) is { } generated)
        {
            generated.InitializeSets(this);
            return;
        }

        if (!SetInitializers.TryGetValue(type, out var initializers))
        {
            initializers = CreateSetInitializers(type);
            SetInitializers.TryAdd(type, initializers);
        }

        foreach (var initializer in initializers)
        {
            initializer.Initialize(this);
        }
    }

    private static SetInitializer[] CreateSetInitializers([DynamicallyAccessedMembers(DynamicTypes.Context)] Type contextType)
    {
        var result = new List<SetInitializer>();
        foreach (var property in ContextServices.SetProperties(contextType))
        {
            if (property.SetMethod is not null)
            {
                result.Add(new SetInitializer(property, null));
            }
            else if (FindBackingField(contextType, property) is { } field)
            {
                result.Add(new SetInitializer(property, field));
            }
        }

        return [.. result];
    }

    private static FieldInfo? FindBackingField([DynamicallyAccessedMembers(DynamicTypes.Context)] Type contextType, PropertyInfo property)
    {
        for (var type = contextType; type != typeof(MicroContext); type = AssumeContext(type.BaseType!))
        {
            if (type.GetField($"<{property.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic) is { } field)
            {
                return field;
            }
        }

        return null;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2068", Justification = "Every type deriving from MicroContext inherits its class-level DynamicallyAccessedMembers annotation.")]
    [return: DynamicallyAccessedMembers(DynamicTypes.Context)]
    private static Type AssumeContext(Type type) => type;

    private sealed class SetInitializer(PropertyInfo property, FieldInfo? backingField)
    {
        private readonly Type _setType = property.PropertyType;

        public void Initialize(MicroContext context)
        {
            if (property.GetMethod is { } getter && getter.Invoke(context, null) is not null)
            {
                return;
            }

            var set = CreateSet(_setType, context);
            if (backingField is not null)
            {
                backingField.SetValue(context, set);
            }
            else
            {
                property.SetValue(context, set);
            }
        }

        [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "MicroSet<T>'s constructor is preserved by the DynamicDependency below; T is annotated on the property's declaring context type.")]
        [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "No new generic instantiation is created: the closed MicroSet<T> type comes from a compiled property signature.")]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicConstructors, typeof(MicroSet<>))]
        private static object CreateSet(Type setType, MicroContext context)
            => Activator.CreateInstance(setType, BindingFlags.Instance | BindingFlags.NonPublic, binder: null, args: [context], culture: null)!;
    }
}
