using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Providers;

namespace Rarugitu.EfMicro;

/// <summary>Immutable options for a context (CTX-2, CTX-5). Build them with <see cref="MicroContextOptionsBuilder"/>.</summary>
public class MicroContextOptions
{
    /// <summary>The <see cref="AppContext"/> switch behind the project property <c>EfMicroAllowClientEvaluation</c> (QRY-8).</summary>
    internal const string AllowClientEvaluationSwitch = "Rarugitu.EfMicro.AllowClientEvaluation";

    private MicroLogger? _logger;
    private bool? _allowClientEvaluation;

    public MicroContextOptions()
        : this(typeof(MicroContext))
    {
    }

    private protected MicroContextOptions(Type contextType) => ContextType = contextType;

    /// <summary>The context type these options are for; <see cref="MicroContext"/> for non-generic options.</summary>
    public Type ContextType { get; }

    /// <summary>The configured database provider, or <see langword="null"/> when none is configured yet.</summary>
    [Experimental("EFMICRO001")]
    public DatabaseProvider? Provider { get; private set; }

    public ILoggerFactory? LoggerFactory { get; private set; }

    /// <summary>Whether parameter values appear in logs and exception messages (DIA-1).</summary>
    public bool IsSensitiveDataLoggingEnabled { get; private set; }

    /// <summary>
    /// Whether queries may run code in their final <c>Select</c> on the client when it has no SQL translation (QRY-8):
    /// as set with <see cref="MicroContextOptionsBuilder.AllowClientEvaluation"/>, otherwise as the application's project
    /// property <c>EfMicroAllowClientEvaluation</c> says. <see langword="false"/> by default.
    /// </summary>
    public bool IsClientEvaluationAllowed
        => _allowClientEvaluation ?? (AppContext.TryGetSwitch(AllowClientEvaluationSwitch, out var allowed) && allowed);

    public NamingConvention NamingConvention { get; private set; }

    /// <summary>Command interceptors, in registration order (DIA-4).</summary>
    public IReadOnlyList<IMicroCommandInterceptor> Interceptors { get; private set; } = [];

    /// <summary>Whether a provider has been configured.</summary>
    public bool IsConfigured => Provider is not null;

    internal MicroLogger Logger => _logger ??= new MicroLogger(LoggerFactory, IsSensitiveDataLoggingEnabled, Provider);

    internal MicroContextOptions WithProvider(DatabaseProvider provider) => Clone(o => o.Provider = provider);

    internal MicroContextOptions WithLoggerFactory(ILoggerFactory? loggerFactory) => Clone(o => o.LoggerFactory = loggerFactory);

    internal MicroContextOptions WithSensitiveDataLogging(bool enabled) => Clone(o => o.IsSensitiveDataLoggingEnabled = enabled);

    internal MicroContextOptions WithClientEvaluation(bool allowed) => Clone(o => o._allowClientEvaluation = allowed);

    internal MicroContextOptions WithNamingConvention(NamingConvention convention) => Clone(o => o.NamingConvention = convention);

    internal MicroContextOptions WithInterceptors(IEnumerable<IMicroCommandInterceptor> interceptors)
        => Clone(o => o.Interceptors = [.. o.Interceptors, .. interceptors]);

    private MicroContextOptions Clone(Action<MicroContextOptions> change)
    {
        var clone = (MicroContextOptions)MemberwiseClone();
        clone._logger = null;
        change(clone);
        return clone;
    }
}

/// <summary>Options for <typeparamref name="TContext"/>; injected into its constructor by DI (CTX-2).</summary>
public sealed class MicroContextOptions<TContext> : MicroContextOptions
    where TContext : MicroContext
{
    public MicroContextOptions()
        : base(typeof(TContext))
    {
    }
}

/// <summary>Builds <see cref="MicroContextOptions"/>. Providers add <c>UseSqlServer</c>/<c>UseNpgsql</c> extension methods.</summary>
public class MicroContextOptionsBuilder
{
    private MicroContextOptions _options;

    public MicroContextOptionsBuilder()
        : this(new MicroContextOptions())
    {
    }

    public MicroContextOptionsBuilder(MicroContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public virtual MicroContextOptions Options => _options;

    /// <summary>Whether a provider has been configured.</summary>
    public virtual bool IsConfigured => _options.IsConfigured;

    /// <summary>Sets the logger factory used for SQL logging (DIA-1). With DI, the registered factory is used by default.</summary>
    public virtual MicroContextOptionsBuilder UseLoggerFactory(ILoggerFactory? loggerFactory)
    {
        _options = _options.WithLoggerFactory(loggerFactory);
        return this;
    }

    /// <summary>Includes parameter values in logs, and the values of a query and of keys in error messages (DIA-1). Do not enable in production.</summary>
    public virtual MicroContextOptionsBuilder EnableSensitiveDataLogging(bool sensitiveDataLoggingEnabled = true)
    {
        _options = _options.WithSensitiveDataLogging(sensitiveDataLoggingEnabled);
        return this;
    }

    /// <summary>
    /// Lets the context's queries run code in their final <c>Select</c> on the client when it has no SQL translation, such
    /// as a call to a C# method (QRY-8). Each such query logs a warning. By default these queries throw; to allow a single
    /// one, call <see cref="MicroQueryableExtensions.AllowClientEvaluation{T}"/> on it. This setting does not change the
    /// build check (EFM1012), which cannot see the options; the project property <c>EfMicroAllowClientEvaluation</c> sets both.
    /// </summary>
    public virtual MicroContextOptionsBuilder AllowClientEvaluation(bool clientEvaluationAllowed = true)
    {
        _options = _options.WithClientEvaluation(clientEvaluationAllowed);
        return this;
    }

    /// <summary>Sets how table and column names are derived (MAP-4).</summary>
    public virtual MicroContextOptionsBuilder UseNamingConvention(NamingConvention namingConvention)
    {
        _options = _options.WithNamingConvention(namingConvention);
        return this;
    }

    /// <summary>Adds command interceptors (DIA-4); they run in registration order.</summary>
    public virtual MicroContextOptionsBuilder AddInterceptors(params IEnumerable<IMicroCommandInterceptor> interceptors)
    {
        ArgumentNullException.ThrowIfNull(interceptors);
        var list = interceptors.ToList();
        if (list.Any(i => i is null))
        {
            throw new ArgumentException("EF Micro: an interceptor is null.", nameof(interceptors));
        }

        _options = _options.WithInterceptors(list);
        return this;
    }

    /// <summary>snake_case names (MAP-4), the norm on PostgreSQL.</summary>
    public virtual MicroContextOptionsBuilder UseSnakeCaseNamingConvention() => UseNamingConvention(NamingConvention.SnakeCase);

    /// <summary>lowercase names (MAP-4).</summary>
    public virtual MicroContextOptionsBuilder UseLowerCaseNamingConvention() => UseNamingConvention(NamingConvention.LowerCase);

    /// <summary>Configures the database provider. Called by provider extension methods (PRV-3).</summary>
    [Experimental("EFMICRO001")]
    public virtual MicroContextOptionsBuilder UseProvider(DatabaseProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _options = _options.WithProvider(provider);
        return this;
    }
}

/// <summary>Builds <see cref="MicroContextOptions{TContext}"/>.</summary>
public class MicroContextOptionsBuilder<TContext> : MicroContextOptionsBuilder
    where TContext : MicroContext
{
    public MicroContextOptionsBuilder()
        : this(new MicroContextOptions<TContext>())
    {
    }

    public MicroContextOptionsBuilder(MicroContextOptions<TContext> options)
        : base(options)
    {
    }

    public new virtual MicroContextOptions<TContext> Options => (MicroContextOptions<TContext>)base.Options;

    public new virtual MicroContextOptionsBuilder<TContext> UseLoggerFactory(ILoggerFactory? loggerFactory)
        => (MicroContextOptionsBuilder<TContext>)base.UseLoggerFactory(loggerFactory);

    public new virtual MicroContextOptionsBuilder<TContext> EnableSensitiveDataLogging(bool sensitiveDataLoggingEnabled = true)
        => (MicroContextOptionsBuilder<TContext>)base.EnableSensitiveDataLogging(sensitiveDataLoggingEnabled);

    public new virtual MicroContextOptionsBuilder<TContext> AllowClientEvaluation(bool clientEvaluationAllowed = true)
        => (MicroContextOptionsBuilder<TContext>)base.AllowClientEvaluation(clientEvaluationAllowed);

    public new virtual MicroContextOptionsBuilder<TContext> UseNamingConvention(NamingConvention namingConvention)
        => (MicroContextOptionsBuilder<TContext>)base.UseNamingConvention(namingConvention);

    public new virtual MicroContextOptionsBuilder<TContext> AddInterceptors(params IEnumerable<IMicroCommandInterceptor> interceptors)
        => (MicroContextOptionsBuilder<TContext>)base.AddInterceptors(interceptors);

    public new virtual MicroContextOptionsBuilder<TContext> UseSnakeCaseNamingConvention()
        => (MicroContextOptionsBuilder<TContext>)base.UseSnakeCaseNamingConvention();

    public new virtual MicroContextOptionsBuilder<TContext> UseLowerCaseNamingConvention()
        => (MicroContextOptionsBuilder<TContext>)base.UseLowerCaseNamingConvention();

    [Experimental("EFMICRO001")]
    public new virtual MicroContextOptionsBuilder<TContext> UseProvider(DatabaseProvider provider)
        => (MicroContextOptionsBuilder<TContext>)base.UseProvider(provider);
}
