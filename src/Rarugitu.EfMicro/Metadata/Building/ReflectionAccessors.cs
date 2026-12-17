using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Infrastructure;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>
/// The reflection fallback for <see cref="PropertyAccessor"/> (ARCHITECTURE.md §8). Under JIT the accessors are compiled
/// to delegates on first use; under NativeAOT plain reflection is used. Generated accessors replace this when available.
/// </summary>
internal sealed class ReflectionPropertyAccessor : PropertyAccessor
{
    private readonly PropertyInfo? _property;
    private readonly FieldInfo? _field;
    private readonly MethodInfo? _getter;
    private readonly MethodInfo? _setter;
    private Func<object, object?>? _compiledGetter;
    private Action<object, object?>? _compiledSetter;
    private int _calls;

    /// <param name="property">The property, reflected from its declaring type.</param>
    /// <param name="field">The field itself, or the backing field of a property without a setter.</param>
    /// <param name="setter">The setter when it is not the property's own (a getter-only override); defaults to the property's.</param>
    public ReflectionPropertyAccessor(PropertyInfo? property, FieldInfo? field, MethodInfo? setter = null)
    {
        _property = property;
        _field = field;
        _getter = property?.GetGetMethod(nonPublic: true);
        _setter = setter ?? property?.GetSetMethod(nonPublic: true);
        if (_getter is null && field is null)
        {
            throw new InvalidOperationException($"EF Micro: member '{property?.Name}' has no getter.");
        }
    }

    public override bool CanSet => _setter is not null || _field is not null;

    public override object? GetValue(object instance)
    {
        if (_compiledGetter is { } compiled)
        {
            return compiled(instance);
        }

        if (ShouldCompile())
        {
            _compiledGetter = CompileGetter();
            return _compiledGetter(instance);
        }

        return _getter is not null ? _getter.Invoke(instance, null) : _field!.GetValue(instance);
    }

    public override void SetValue(object instance, object? value)
    {
        if (_compiledSetter is { } compiled)
        {
            compiled(instance, value);
            return;
        }

        if (_setter is not null)
        {
            if (ShouldCompile() && !instance.GetType().IsValueType)
            {
                _compiledSetter = CompileSetter();
                _compiledSetter(instance, value);
                return;
            }

            _setter.Invoke(instance, [value]);
            return;
        }

        if (_field is not null)
        {
            _field.SetValue(instance, value);
            return;
        }

        throw new InvalidOperationException($"EF Micro: property '{_property?.DeclaringType?.Name}.{_property?.Name}' cannot be set: it has no setter, init accessor or backing field.");
    }

    private bool ShouldCompile() => RuntimeFeature.IsDynamicCodeCompiled && Interlocked.Increment(ref _calls) > 2;

    private Func<object, object?> CompileGetter()
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var declaring = (_property?.DeclaringType ?? _field!.DeclaringType)!;
        Expression access = _getter is not null
            ? Expression.Property(Expression.Convert(instance, declaring), _property!)
            : Expression.Field(Expression.Convert(instance, declaring), _field!);
        return Expression.Lambda<Func<object, object?>>(Expression.Convert(access, typeof(object)), instance).Compile();
    }

    private Action<object, object?> CompileSetter()
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var value = Expression.Parameter(typeof(object), "value");
        // Calls the setter method itself: it may be a private setter of a base class or the inherited setter of a
        // getter-only override, which a property assignment through the derived declaration cannot reach.
        var declaring = _setter!.DeclaringType!;
        var body = Expression.Call(
            Expression.Convert(instance, declaring),
            _setter,
            Expression.Convert(value, _setter.GetParameters()[0].ParameterType));
        return Expression.Lambda<Action<object, object?>>(body, instance, value).Compile();
    }
}

/// <summary>Creates constructor factories for the reflection fallback.</summary>
internal static class ReflectionFactories
{
    public static Func<object?[], object> ForConstructor(ConstructorInfo constructor)
    {
        if (RuntimeFeature.IsDynamicCodeCompiled && !constructor.DeclaringType!.IsValueType)
        {
            Func<object?[], object>? compiled = null;
            var calls = 0;
            return args =>
            {
                if (compiled is not null)
                {
                    return compiled(args);
                }

                if (Interlocked.Increment(ref calls) > 2)
                {
                    compiled = Compile(constructor);
                    return compiled(args);
                }

                return constructor.Invoke(args);
            };
        }

        return constructor.Invoke;
    }

    public static Func<object?[], object> ForStructDefault([DynamicallyAccessedMembers(DynamicTypes.Entity)] Type type)
        => _ => Activator.CreateInstance(type)!;

    private static Func<object?[], object> Compile(ConstructorInfo constructor)
    {
        var args = Expression.Parameter(typeof(object?[]), "args");
        var parameters = constructor.GetParameters();
        var arguments = new Expression[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            arguments[i] = Expression.Convert(Expression.ArrayIndex(args, Expression.Constant(i)), parameters[i].ParameterType);
        }

        return Expression.Lambda<Func<object?[], object>>(Expression.Convert(Expression.New(constructor, arguments), typeof(object)), args).Compile();
    }
}
