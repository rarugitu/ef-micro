using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Rarugitu.EfMicro;

/// <summary>Registers EF Micro contexts with dependency injection (CTX-2, CTX-6).</summary>
public static class MicroServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TContext"/> (scoped by default) with its options as a singleton. The registered
    /// <see cref="ILoggerFactory"/> is used unless the options set one.
    /// </summary>
    public static IServiceCollection AddMicroContext<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TContext>(
        this IServiceCollection services,
        Action<MicroContextOptionsBuilder<TContext>>? optionsAction = null,
        ServiceLifetime contextLifetime = ServiceLifetime.Scoped,
        ServiceLifetime optionsLifetime = ServiceLifetime.Singleton)
        where TContext : MicroContext
        => services.AddMicroContext<TContext>(
            optionsAction is null ? null : (Action<IServiceProvider, MicroContextOptionsBuilder<TContext>>)((_, b) => optionsAction(b)),
            contextLifetime,
            optionsLifetime);

    /// <summary>Registers <typeparamref name="TContext"/>, configuring options with access to the service provider.</summary>
    public static IServiceCollection AddMicroContext<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TContext>(
        this IServiceCollection services,
        Action<IServiceProvider, MicroContextOptionsBuilder<TContext>>? optionsAction,
        ServiceLifetime contextLifetime = ServiceLifetime.Scoped,
        ServiceLifetime optionsLifetime = ServiceLifetime.Singleton)
        where TContext : MicroContext
    {
        ArgumentNullException.ThrowIfNull(services);
        AddOptions(services, optionsAction, optionsLifetime);
        services.TryAdd(new ServiceDescriptor(typeof(TContext), typeof(TContext), contextLifetime));
        return services;
    }

    /// <summary>
    /// Registers <see cref="IMicroContextFactory{TContext}"/> as a singleton (CTX-6), and <typeparamref name="TContext"/>
    /// itself, created by the factory, unless it is already registered: scoped, or transient for a transient factory (like
    /// EF Core's <c>AddDbContextFactory</c>).
    /// </summary>
    public static IServiceCollection AddMicroContextFactory<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TContext>(
        this IServiceCollection services,
        Action<MicroContextOptionsBuilder<TContext>>? optionsAction = null,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TContext : MicroContext
        => services.AddMicroContextFactory<TContext>(
            optionsAction is null ? null : (Action<IServiceProvider, MicroContextOptionsBuilder<TContext>>)((_, b) => optionsAction(b)),
            lifetime);

    /// <summary>
    /// Registers <see cref="IMicroContextFactory{TContext}"/>, configuring options with access to the service provider
    /// (CTX-6), and <typeparamref name="TContext"/> itself, created by the factory, unless it is already registered:
    /// scoped, or transient for a transient factory (like EF Core's <c>AddDbContextFactory</c>).
    /// </summary>
    public static IServiceCollection AddMicroContextFactory<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TContext>(
        this IServiceCollection services,
        Action<IServiceProvider, MicroContextOptionsBuilder<TContext>>? optionsAction,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TContext : MicroContext
    {
        ArgumentNullException.ThrowIfNull(services);
        AddOptions(services, optionsAction, lifetime == ServiceLifetime.Scoped ? ServiceLifetime.Scoped : ServiceLifetime.Singleton);
        services.TryAdd(new ServiceDescriptor(typeof(IMicroContextFactory<TContext>), typeof(MicroContextFactory<TContext>), lifetime));
        services.TryAdd(new ServiceDescriptor(
            typeof(TContext),
            sp => sp.GetRequiredService<IMicroContextFactory<TContext>>().CreateContext(),
            lifetime == ServiceLifetime.Transient ? ServiceLifetime.Transient : ServiceLifetime.Scoped));
        return services;
    }

    private static void AddOptions<TContext>(IServiceCollection services, Action<IServiceProvider, MicroContextOptionsBuilder<TContext>>? optionsAction, ServiceLifetime lifetime)
        where TContext : MicroContext
    {
        services.TryAdd(new ServiceDescriptor(
            typeof(MicroContextOptions<TContext>),
            sp =>
            {
                var builder = new MicroContextOptionsBuilder<TContext>();
                if (sp.GetService<ILoggerFactory>() is { } loggerFactory)
                {
                    builder.UseLoggerFactory(loggerFactory);
                }

                optionsAction?.Invoke(sp, builder);
                return builder.Options;
            },
            lifetime));
        services.TryAdd(new ServiceDescriptor(typeof(MicroContextOptions), sp => sp.GetRequiredService<MicroContextOptions<TContext>>(), lifetime));
    }
}

/// <summary>Creates context instances where there is no DI scope (CTX-6).</summary>
public interface IMicroContextFactory<TContext>
    where TContext : MicroContext
{
    TContext CreateContext();

    ValueTask<TContext> CreateContextAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(CreateContext());
}

internal sealed class MicroContextFactory<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TContext>(IServiceProvider serviceProvider)
    : IMicroContextFactory<TContext>
    where TContext : MicroContext
{
    private readonly ObjectFactory<TContext> _factory = ActivatorUtilities.CreateFactory<TContext>([]);

    public TContext CreateContext() => _factory(serviceProvider, null);
}
