using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Rarugitu.EfMicro;

/// <summary>Collects <c>SetProperty</c> calls for <c>ExecuteUpdateAsync</c> (WRT-5). Mirrors EF Core 10.</summary>
public sealed class UpdateSettersBuilder<TSource>
{
    private readonly List<UpdateSetter> _setters = [];

    internal UpdateSettersBuilder()
    {
    }

    internal IReadOnlyList<UpdateSetter> Setters => _setters;

    /// <summary>Sets a property to a value; the value is sent as a parameter.</summary>
    public UpdateSettersBuilder<TSource> SetProperty<TProperty>(Expression<Func<TSource, TProperty>> propertyExpression, TProperty valueExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        _setters.Add(new UpdateSetter(propertyExpression, ParameterizedValue.Create(valueExpression)));
        return this;
    }

    /// <summary>Sets a property to an expression over the row, e.g. <c>o => o.Total * 1.1m</c>.</summary>
    public UpdateSettersBuilder<TSource> SetProperty<TProperty>(Expression<Func<TSource, TProperty>> propertyExpression, Expression<Func<TSource, TProperty>> valueExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        ArgumentNullException.ThrowIfNull(valueExpression);
        _setters.Add(new UpdateSetter(propertyExpression, valueExpression));
        return this;
    }
}

/// <summary>One setter of an ExecuteUpdate: the property lambda and the value (an expression or a lambda over the row).</summary>
internal sealed record UpdateSetter(LambdaExpression Property, Expression Value);

/// <summary>Wraps a value so parameter extraction turns it into a SQL parameter, not a literal (QRY-9).</summary>
internal static class ParameterizedValue
{
    public static Expression Create<T>(T value)
        => Expression.Field(Expression.Constant(new StrongBox<T>(value)), typeof(StrongBox<T>).GetField(nameof(StrongBox<T>.Value))!);
}
