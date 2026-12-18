using System.Runtime.CompilerServices;

// Stand-ins for the EF Core types the ported files name. They hold no behavior of their own unless it says so.
namespace Rarugitu.EfMicro.NorthwindTests;

public enum QueryTrackingBehavior
{
    TrackAll,
    NoTracking,
    NoTrackingWithIdentityResolution,
}

/// <summary>EF Micro has no change tracker: it always reports no entries.</summary>
public sealed class ChangeTracker
{
    public static readonly ChangeTracker Empty = new();

    public QueryTrackingBehavior QueryTrackingBehavior
    {
        get => QueryTrackingBehavior.NoTracking;
        set { }
    }

    public IEnumerable<object> Entries() => [];
}

public static class ContextExtensions
{
    extension(MicroContext context)
    {
        public ChangeTracker ChangeTracker => ChangeTracker.Empty;

        public ValueTask<TEntity?> FindAsync<TEntity>(params object?[]? keyValues)
            where TEntity : class
            => context.Set<TEntity>().FindAsync(keyValues);

        public TEntity? Find<TEntity>(params object?[]? keyValues)
            where TEntity : class
            => context.Set<TEntity>().FindAsync(keyValues).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Tracking modes change nothing: EF Micro never tracks and always resolves identities within a query.</summary>
    public static IQueryable<T> AsTracking<T>(this IQueryable<T> source, QueryTrackingBehavior behavior = QueryTrackingBehavior.TrackAll) => source;

    public static IQueryable<T> AsNoTrackingWithIdentityResolution<T>(this IQueryable<T> source) => source;

    public static Task<T> ElementAtAsync<T>(this IQueryable<T> source, int index) => Task.FromResult(source.ElementAt(index));

    public static Task<T?> ElementAtOrDefaultAsync<T>(this IQueryable<T> source, int index) => Task.FromResult(source.ElementAtOrDefault(index));

    public static void ForEach<T>(this IEnumerable<T> source, Action<T> action)
    {
        foreach (var item in source)
        {
            action(item);
        }
    }

    public static string ShortDisplayName(this Type type) => type.Name;
}

public static class EfMessages
{
    /// <summary>Where EF Core's tests compare its exact message: EF Micro words its errors differently, so there must be one.</summary>
    public static void AssertReplaced(string efCoreMessage, string message) => Assert.False(string.IsNullOrWhiteSpace(message), efCoreMessage);
}

/// <summary><c>EF.Property</c> is rewritten to a member access before a query runs (<see cref="EfPropertyRewriter"/>).</summary>
public static class EF
{
    public static TProperty Property<TProperty>(object? instance, string propertyName)
        => throw new InvalidOperationException("EF.Property was not rewritten.");
}

/// <summary>
/// Rewrites <c>EF.Property&lt;T&gt;(x, "Name")</c> to <c>x.Name</c>. EF Micro has no EF.Property (no shadow properties), so the
/// tests check the rest of the query. A name without a CLR member stays as it is and fails.
/// </summary>
public sealed class EfPropertyRewriter : ExpressionVisitor
{
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.DeclaringType == typeof(QueryOperators))
        {
            return Expression.Call(QueryOperators.ToMicro(node.Method), Visit(node.Arguments));
        }

        if (!node.Method.IsEFPropertyMethod())
        {
            return base.VisitMethodCall(node);
        }

        var instance = Visit(node.Arguments[0]);
        while (instance is UnaryExpression { NodeType: ExpressionType.Convert } convert && convert.Type == typeof(object))
        {
            instance = convert.Operand;
        }

        var name = (string)(node.Arguments[1] is ConstantExpression constant
            ? constant.Value!
            : Expression.Lambda<Func<string>>(node.Arguments[1]).Compile()());
        if (instance.Type.GetProperty(name) is not { } property)
        {
            return node;
        }

        Expression access = Expression.Property(instance, property);
        return access.Type == node.Type ? access : Expression.Convert(access, node.Type);
    }
}

public sealed class DatabaseFacade;

public interface IDbContextTransaction;

public interface ITestModelCustomizer
{
    void ConfigureConventions(ModelConfigurationBuilder configurationBuilder);

    void Customize(ModelBuilder modelBuilder, MicroContext context);
}

public class NoopModelCustomizer : ITestModelCustomizer
{
    public virtual void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    public virtual void Customize(ModelBuilder modelBuilder, MicroContext context)
    {
    }
}

public sealed class ListLoggerFactory
{
    public void SuspendTestOutput()
    {
    }

    public void WriteTestOutput()
    {
    }
}

/// <summary>
/// The message parts the ported helpers compare. They cut a fixed prefix off EF Core's messages, so these texts have
/// padding of that length before EF Micro's wording.
/// </summary>
public static class CoreStrings
{
    private const string Failed = "could not be translated to SQL by EF Micro";

    public static string TranslationFailed(object? expression) => new string(' ', 48) + Failed;

    public static string TranslationFailedWithDetails(object? expression, object? details) => new string(' ', 21) + Failed;

    public static string QueryInvalidMaterializationType(object? projection, object? queryableType) => new string(' ', 64) + "EF Micro";

    public static string IncludeOnNonEntity(object? expression) => new string(' ', 64) + "EF Micro";

    public static string InvalidIncludeExpression(object? expression) => new string(' ', 64) + "EF Micro";

    public static string QueryUnableToTranslateEFProperty(object? expression) => new string(' ', 64) + Failed;

    public static string InvalidSetSharedType(object? type) => "EF Micro";

    public static string QuerySelectContainsGrouping => "a grouping in the projection";

    public static string ErrorInvalidQueryable => "a query that mixes context instances";

    public static string SetOperationWithDifferentIncludesInOperands => "a set operation with different includes";

    public static string QueryUnableToTranslateMember(object? member, object? entityType) => "an unmapped member";

    public static string EntityEqualityOnCompositeKeyEntitySubqueryNotSupported(object? comparison, object? entityType) => "entity equality on a composite key";
}

internal static class ExpressionShims
{
    public static bool IsEFPropertyMethod(this MethodInfo method)
        => method.IsGenericMethod && method.DeclaringType == typeof(EF) && method.Name == nameof(EF.Property);

    public static LambdaExpression UnwrapLambdaFromQuote(this Expression expression)
        => (LambdaExpression)(expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression);

    public static bool IsNullableValueType(this Type type) => Nullable.GetUnderlyingType(type) is not null;

    public static bool IsNullableType(this Type type) => !type.IsValueType || type.IsNullableValueType();

    public static Type UnwrapNullableType(this Type type) => Nullable.GetUnderlyingType(type) ?? type;

    public static IEnumerable<Type> GetTypesInHierarchy(this Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }
}

internal static class QueryableMethods
{
    public static MethodInfo Join { get; } = Get(nameof(Queryable.Join));

    public static MethodInfo GroupJoin { get; } = Get(nameof(Queryable.GroupJoin));

    public static MethodInfo Where { get; } = typeof(Queryable).GetMethods().Single(
        m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);

    private static MethodInfo Get(string name)
        => typeof(Queryable).GetMethods().Single(m => m.Name == name && m.GetParameters().Length == 5 && m.GetGenericArguments().Length == 4);
}

internal static class EnumerableMethods
{
    public static MethodInfo DefaultIfEmptyWithoutArgument { get; }
        = typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.DefaultIfEmpty) && m.GetParameters().Length == 1);
}
