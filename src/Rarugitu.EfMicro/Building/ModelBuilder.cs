using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata.Building;

namespace Rarugitu.EfMicro;

/// <summary>Configures the model in <c>OnModelCreating</c> (MAP-3). Mirrors EF Core's <c>ModelBuilder</c>.</summary>
public class ModelBuilder
{
    // Configuration classes the generated code applied for this context, by entity type (S-2, G-4), and whether it is
    // applying them now. Created on first use and keyed by reference types: a set of tuples is JIT-compiled at start-up
    // (PRD §9).
    private Dictionary<Type, HashSet<Type>>? _generatedConfigurations;
    private bool _applyingGeneratedConfigurations;

    internal ModelBuilder(Model model) => Model = model;

    internal Model Model { get; }

    /// <summary>Returns a builder for <typeparamref name="TEntity"/>, adding it to the model if needed.</summary>
    public virtual EntityTypeBuilder<TEntity> Entity<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TEntity>()
        where TEntity : class
        => new(Model.GetOrAddEntityType(typeof(TEntity)));

    /// <summary>Configures <typeparamref name="TEntity"/>.</summary>
    public virtual ModelBuilder Entity<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TEntity>(Action<EntityTypeBuilder<TEntity>> buildAction)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(buildAction);
        buildAction(Entity<TEntity>());
        return this;
    }

    /// <summary>Applies an <see cref="IEntityTypeConfiguration{TEntity}"/>.</summary>
    /// <remarks>
    /// The source generator applies the context's parameterless configuration classes before <c>OnModelCreating</c> runs
    /// (MAP-3). If <c>OnModelCreating</c> applies one of those classes to the same entity type again in a way the generator
    /// can't see (through a delegate, or a helper in another assembly), the call does nothing, so
    /// <see cref="IEntityTypeConfiguration{TEntity}.Configure"/> does not run twice. Every other call runs
    /// <see cref="IEntityTypeConfiguration{TEntity}.Configure"/>, as in EF Core, including repeated calls with the same
    /// class.
    /// </remarks>
    public virtual ModelBuilder ApplyConfiguration<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TEntity>(IEntityTypeConfiguration<TEntity> configuration)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (_applyingGeneratedConfigurations ? !AddGeneratedConfiguration(configuration.GetType(), typeof(TEntity)) : IsGeneratedConfiguration(configuration.GetType(), typeof(TEntity)))
        {
            return this;
        }

        configuration.Configure(Entity<TEntity>());
        return this;
    }

    private bool AddGeneratedConfiguration(Type configuration, Type entity)
    {
        _generatedConfigurations ??= [];
        if (!_generatedConfigurations.TryGetValue(entity, out var classes))
        {
            _generatedConfigurations.Add(entity, classes = []);
        }

        return classes.Add(configuration);
    }

    private bool IsGeneratedConfiguration(Type configuration, Type entity)
        => _generatedConfigurations is not null && _generatedConfigurations.TryGetValue(entity, out var classes) && classes.Contains(configuration);

    /// <summary>Runs the generated code that applies the context's configuration classes (S-2, G-4).</summary>
    internal void ApplyGeneratedConfigurations(Action<ModelBuilder> applyConfigurations)
    {
        _applyingGeneratedConfigurations = true;
        try
        {
            applyConfigurations(this);
        }
        finally
        {
            _applyingGeneratedConfigurations = false;
        }
    }

    /// <summary>Excludes <typeparamref name="TEntity"/> from the model.</summary>
    public virtual ModelBuilder Ignore<TEntity>()
        where TEntity : class
    {
        Model.EnsureMutable();
        Model.IgnoredTypes.Add(typeof(TEntity));
        Model.RemoveEntityType(typeof(TEntity));
        return this;
    }

    /// <summary>Sets the default schema for tables without an explicit schema.</summary>
    public virtual ModelBuilder HasDefaultSchema(string? schema)
    {
        Model.EnsureMutable();
        Model.DefaultSchema = schema;
        return this;
    }
}

/// <summary>Configures an entity type in a separate class (MAP-3). The source generator discovers implementations.</summary>
public interface IEntityTypeConfiguration<TEntity>
    where TEntity : class
{
    void Configure(EntityTypeBuilder<TEntity> builder);
}
