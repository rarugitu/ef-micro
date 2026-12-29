using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata.Conventions;

namespace Rarugitu.EfMicro.Metadata;

/// <summary>
/// Converts property values to and from the value stored in the database (VAL-3).
/// Converters are never called with <see langword="null"/>: nulls map to NULL and back.
/// </summary>
public abstract class ValueConverter
{
    protected ValueConverter(Type modelClrType, Type providerClrType)
    {
        ArgumentNullException.ThrowIfNull(modelClrType);
        ArgumentNullException.ThrowIfNull(providerClrType);
        ModelClrType = modelClrType;
        ProviderClrType = providerClrType;
    }

    /// <summary>The CLR type of the property (without <see cref="Nullable{T}"/>).</summary>
    public Type ModelClrType { get; }

    /// <summary>The CLR type sent to and read from the database.</summary>
    public Type ProviderClrType { get; }

    /// <summary>Converts a non-null model value to the provider value.</summary>
    public abstract Func<object?, object?> ConvertToProvider { get; }

    /// <summary>Converts a non-null provider value to the model value.</summary>
    public abstract Func<object?, object?> ConvertFromProvider { get; }

    /// <summary>The conversion to the provider as an expression, when available (generated and typed converters).</summary>
    public virtual LambdaExpression? ConvertToProviderLambda => null;

    /// <summary>The conversion from the provider as an expression, when available (generated and typed converters).</summary>
    public virtual LambdaExpression? ConvertFromProviderLambda => null;

    /// <summary>
    /// Whether the converter stores an enum as its number in a numeric type, so SQL can compute with the stored value as
    /// C# does with the cast enum. Only conversions whose stored value is known to be the number say so.
    /// </summary>
    internal virtual bool StoresEnumNumber => false;

    /// <summary>Returns a converter that applies this converter and then <paramref name="inner"/> (model → this → inner).</summary>
    public ValueConverter ComposeWith(ValueConverter inner) => new CompositeValueConverter(this, inner);

    /// <summary>The two converters of a <see cref="ComposeWith"/> result.</summary>
    internal virtual (ValueConverter Outer, ValueConverter Inner)? Composition => null;

    private sealed class CompositeValueConverter : ValueConverter
    {
        public CompositeValueConverter(ValueConverter outer, ValueConverter inner)
            : base(outer.ModelClrType, inner.ProviderClrType)
        {
            Composition = (outer, inner);
            ConvertToProvider = v => v is null || outer.ConvertToProvider(v) is not { } converted ? null : inner.ConvertToProvider(converted);
            ConvertFromProvider = v => v is null ? null : outer.ConvertFromProvider(inner.ConvertFromProvider(v));
            StoresEnumNumber = outer.StoresEnumNumber && inner is RuntimeConverters.CastingConverter && BuiltInConverterFactory.IsNumeric(inner.ProviderClrType);
        }

        internal override bool StoresEnumNumber { get; }

        internal override (ValueConverter Outer, ValueConverter Inner)? Composition { get; }

        public override Func<object?, object?> ConvertToProvider { get; }

        public override Func<object?, object?> ConvertFromProvider { get; }
    }
}

/// <summary>A strongly typed value converter defined by two expressions, as in EF Core (VAL-3).</summary>
public class ValueConverter<TModel, TProvider> : ValueConverter
{
    private Func<TModel, TProvider>? _toProvider;
    private Func<TProvider, TModel>? _fromProvider;
    private Func<object?, object?>? _toProviderUntyped;
    private Func<object?, object?>? _fromProviderUntyped;

    public ValueConverter(
        Expression<Func<TModel, TProvider>> convertToProviderExpression,
        Expression<Func<TProvider, TModel>> convertFromProviderExpression)
        : base(Nullable.GetUnderlyingType(typeof(TModel)) ?? typeof(TModel), Nullable.GetUnderlyingType(typeof(TProvider)) ?? typeof(TProvider))
    {
        ArgumentNullException.ThrowIfNull(convertToProviderExpression);
        ArgumentNullException.ThrowIfNull(convertFromProviderExpression);
        ConvertToProviderExpression = convertToProviderExpression;
        ConvertFromProviderExpression = convertFromProviderExpression;
    }

    public Expression<Func<TModel, TProvider>> ConvertToProviderExpression { get; }

    public Expression<Func<TProvider, TModel>> ConvertFromProviderExpression { get; }

    public override LambdaExpression ConvertToProviderLambda => ConvertToProviderExpression;

    public override LambdaExpression ConvertFromProviderLambda => ConvertFromProviderExpression;

    /// <summary>True for <c>HasConversion(v => (int)v, v => (Status)v)</c>.</summary>
    internal override bool StoresEnumNumber
        => ModelClrType.IsEnum && BuiltInConverterFactory.IsNumeric(ProviderClrType)
           && ConvertToProviderExpression.Body is UnaryExpression { NodeType: ExpressionType.Convert, Method: null, Operand: ParameterExpression };

    /// <summary>The compiled typed conversion to the provider (interpreted under NativeAOT).</summary>
    public Func<TModel, TProvider> ConvertToProviderTyped => _toProvider ??= ConvertToProviderExpression.Compile(preferInterpretation: !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled);

    /// <summary>The compiled typed conversion from the provider (interpreted under NativeAOT).</summary>
    public Func<TProvider, TModel> ConvertFromProviderTyped => _fromProvider ??= ConvertFromProviderExpression.Compile(preferInterpretation: !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled);

    public override Func<object?, object?> ConvertToProvider
        => _toProviderUntyped ??= v => v is null ? null : ConvertToProviderTyped((TModel)v);

    public override Func<object?, object?> ConvertFromProvider
        => _fromProviderUntyped ??= v => v is null ? null : ConvertFromProviderTyped((TProvider)v);
}
