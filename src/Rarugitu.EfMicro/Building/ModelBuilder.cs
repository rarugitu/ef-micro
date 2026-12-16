using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata.Building;

namespace Rarugitu.EfMicro;

/// <summary>Configures the model in <c>OnModelCreating</c> (MAP-3). Mirrors EF Core's <c>ModelBuilder</c>.</summary>
public class ModelBuilder
{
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
    public virtual ModelBuilder ApplyConfiguration<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TEntity>(IEntityTypeConfiguration<TEntity> configuration)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(configuration);
        configuration.Configure(Entity<TEntity>());
        return this;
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
