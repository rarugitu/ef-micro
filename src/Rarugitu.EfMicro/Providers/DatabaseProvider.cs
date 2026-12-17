using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.Providers;

/// <summary>
/// The provider SPI (ARCHITECTURE.md §7, PRV-3): dialect, type mapping, SQL generation and translators, plus the
/// connection source configured with <c>UseSqlServer</c>/<c>UseNpgsql</c> (CTX-5). One instance per options instance;
/// dialect services must be stateless and may be shared.
/// </summary>
[Experimental("EFMICRO001")]
public abstract class DatabaseProvider
{
    private SqlExpressionFactory? _sqlExpressionFactory;

    /// <summary>A short provider name, e.g. <c>SqlServer</c> or <c>PostgreSql</c>.</summary>
    public abstract string Name { get; }

    /// <summary>The maximum number of parameters in one command.</summary>
    public abstract int MaxParameterCount { get; }

    /// <summary>Whether predicates can be projected as values directly (false on SQL Server, which needs CASE).</summary>
    public abstract bool SupportsBooleanPredicatesInProjection { get; }

    /// <summary>Creates a new, closed connection when neither a data source nor a user connection is configured.</summary>
    public abstract DbConnection CreateConnection();

    /// <summary>The configured data source (e.g. <c>NpgsqlDataSource</c>), if any.</summary>
    public virtual DbDataSource? DataSource => null;

    /// <summary>A user-supplied connection. EF Micro never disposes it and restores its state (CTX-5, TX-4).</summary>
    public virtual DbConnection? Connection => null;

    /// <summary>The command timeout in seconds, or <see langword="null"/> for the ADO.NET default.</summary>
    public virtual int? CommandTimeout => null;

    /// <summary>The maximum number of statements batched in one command (WRT-2).</summary>
    public virtual int MaxBatchSize => 42;

    public abstract TypeMappingSource TypeMappings { get; }

    /// <summary>Creates a SQL generator; generators are stateful, so a new one is created per rendering.</summary>
    public abstract QuerySqlGenerator CreateQuerySqlGenerator();

    public abstract UpdateSqlGenerator UpdateSqlGenerator { get; }

    public virtual IReadOnlyList<IMethodCallTranslator> MethodTranslators => [];

    public virtual IReadOnlyList<IMemberTranslator> MemberTranslators => [];

    public virtual SqlExpressionFactory SqlExpressionFactory => _sqlExpressionFactory ??= new SqlExpressionFactory(TypeMappings);

    /// <summary>Provider post-processing of a translated tree (e.g. SQL Server boolean search conditions).</summary>
    public virtual SqlExpression PostProcess(SqlExpression expression) => expression;

    /// <summary>Quotes an identifier.</summary>
    public abstract string DelimitIdentifier(string identifier);

    /// <summary>
    /// How the database compares delimited identifiers, e.g. to find two properties mapped to the same column. The default
    /// ignores case (SQL Server with its default collations); a database whose quoted identifiers are case-sensitive
    /// (PostgreSQL) returns <see cref="StringComparer.Ordinal"/>.
    /// </summary>
    public virtual StringComparer IdentifierComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>The default schema of the database, if the provider has one.</summary>
    public virtual string? DefaultSchema => null;

    /// <summary>The column holding a database-generated row version when the provider uses a system column (PostgreSQL <c>xmin</c>).</summary>
    public virtual string? RowVersionColumnName => null;

    /// <summary>
    /// The part of this provider's configuration that affects the model, translation and SQL generation. Contexts whose
    /// options have equal keys share one model and plan cache (ARCHITECTURE.md §5). Connection settings are not part of it.
    /// </summary>
    public virtual object ServiceCacheKey => GetType();

    /// <summary>Adds provider-specific model errors (e.g. unsupported row version types) to <paramref name="errors"/>.</summary>
    public virtual void ValidateModel(IModel model, ICollection<string> errors)
    {
    }
}

/// <summary>Translates a method call to SQL, or returns <see langword="null"/> when it does not handle it (QRY-4).</summary>
[Experimental("EFMICRO001")]
public interface IMethodCallTranslator
{
    SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory sqlExpressionFactory);
}

/// <summary>Translates a property or field access to SQL, or returns <see langword="null"/> when it does not handle it (QRY-4).</summary>
[Experimental("EFMICRO001")]
public interface IMemberTranslator
{
    SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, SqlExpressionFactory sqlExpressionFactory);
}
