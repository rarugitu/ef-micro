using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Internal;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// The members of an object that a query constructs, <c>new Row(o.Id, o.Name)</c>. A constructor can do anything with its
/// arguments, so a member is known only where the compiler or .NET wrote the constructor: a positional record, an anonymous
/// type, a tuple, a <see cref="KeyValuePair{TKey, TValue}"/>, a date or a time.
/// </summary>
/// <remarks>
/// Nothing in metadata says "positional record". Its sign is the <c>Deconstruct</c> method that the compiler adds for the
/// primary constructor, with an <c>out</c> parameter for each parameter: a class can only have a hand-written one, without
/// <see cref="CompilerGeneratedAttribute"/>. Trimming would remove it, so the source generator keeps it for every record
/// that a query constructs.
/// </remarks>
internal static class ConstructedObject
{
    // The record members that generated code reports, by assembly.
    private static readonly ConditionalWeakTable<Assembly, HashSet<(string, string)>> ChangedMembers = [];

    /// <summary>The constructor argument that is the value of <paramref name="member"/>, or <see langword="null"/> when that is not known.</summary>
    public static Expression? FindArgument(NewExpression @new, MemberInfo member)
    {
        if (@new.Members is { } members)
        {
            for (var i = 0; i < members.Count; i++)
            {
                if (QueryTranslator.SameMember(members[i], member))
                {
                    return @new.Arguments[i];
                }
            }
        }

        var parameters = @new.Constructor?.GetParameters() ?? [];
        var isFrameworkValue = IsFrameworkValue(@new.Type, parameters);
        var memberType = (member as PropertyInfo)?.PropertyType ?? (member as FieldInfo)?.FieldType;
        for (var i = 0; i < parameters.Length; i++)
        {
            if (isFrameworkValue
                    ? string.Equals(parameters[i].Name, member.Name, StringComparison.OrdinalIgnoreCase) && parameters[i].ParameterType == memberType
                    : parameters[i].Name == member.Name && IsPositionalRecord(@new.Type, parameters) && KeepsParameter(@new.Type, member.Name))
            {
                return @new.Arguments[i];
            }
        }

        return null;
    }

    /// <summary>Whether two objects made by this expression are equal exactly when their arguments are.</summary>
    public static bool IsKnownByArguments(NewExpression @new)
    {
        if (@new.Arguments.Count == 0 || @new.Members is not null)
        {
            return true;
        }

        var parameters = @new.Constructor!.GetParameters();
        return IsFrameworkValue(@new.Type, parameters)
               || (IsPositionalRecord(@new.Type, parameters) && Array.TrueForAll(parameters, p => KeepsParameter(@new.Type, p.Name!)));
    }

    /// <summary>What an error adds under NativeAOT: a positional record may only have lost its sign.</summary>
    public static string TrimmingHint(Type type)
        => RuntimeFeature.IsDynamicCodeSupported || FindDeconstruct(type) is not null
            ? string.Empty
            : $" If '{type.Name}' is a positional record, trimming removed its Deconstruct method: the project with the query must reference Rarugitu.EfMicro, whose source generator keeps it.";

    /// <summary>
    /// The types of .NET that store their constructor's arguments. Dates and times check the parts instead of normalizing
    /// them; the parts of another calendar are not theirs. <see cref="TimeSpan"/> is not one: <c>new TimeSpan(0, 70, 0).Minutes</c> is 10.
    /// </summary>
    private static bool IsFrameworkValue(Type type, ParameterInfo[] parameters)
        => type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly)
            ? !Array.Exists(parameters, p => p.ParameterType == typeof(System.Globalization.Calendar))
            : type.IsGenericType
              && (type.GetGenericTypeDefinition() is var definition && (definition == typeof(KeyValuePair<,>) || definition == typeof(Nullable<>))
                  || (typeof(ITuple).IsAssignableFrom(type) && type.Assembly == typeof(ValueTuple<>).Assembly));

    /// <summary>Whether <paramref name="type"/> is a positional record and <paramref name="constructor"/> are the parameters of its primary constructor.</summary>
    private static bool IsPositionalRecord(Type type, ParameterInfo[] constructor)
        => FindDeconstruct(type) is { } positions
           && positions.Length == constructor.Length
           && positions.Zip(constructor).All(p => p.First.Name == p.Second.Name && p.First.ParameterType.GetElementType() == p.Second.ParameterType);

    /// <summary>
    /// Whether the property that <paramref name="name"/> names in the positional record <paramref name="type"/> is the one
    /// the compiler made for the parameter. A record that inherits the property passes its parameter to the base record.
    /// </summary>
    private static bool KeepsParameter(Type type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (FindDeconstruct(current) is not { } positions || !Array.Exists(positions, p => p.Name == name) || IsChanged(current, name))
            {
                return false;
            }

            if (FindDeclaredProperty(current, name) is { } property)
            {
                // Accessors written by hand, or no setter: the record declares the property itself.
                return IsCompilerGenerated(property.GetMethod) && IsCompilerGenerated(property.SetMethod);
            }
        }

        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The property is the one the query reads, whose metadata the query keeps, or an override of it that generated code keeps.")]
    private static PropertyInfo? FindDeclaredProperty(Type type, string name)
        => type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);

    /// <summary>The parameters of the <c>Deconstruct</c> method that the compiler adds to a positional record.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Generated code keeps the method for the records that queries construct; without it the record is rejected, never misread.")]
    private static ParameterInfo[]? FindDeconstruct(Type type)
    {
        foreach (var method in type.GetMember("Deconstruct", MemberTypes.Method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            if (IsCompilerGenerated((MethodInfo)method))
            {
                return ((MethodInfo)method).GetParameters();
            }
        }

        return null;
    }

    /// <summary>Whether generated code reports that the record declares the member itself, or changes the parameter on its way to the base record.</summary>
    private static bool IsChanged(Type type, string member)
        => ChangedMembers.GetValue(type.Assembly, static assembly => [.. assembly.GetCustomAttributes<GeneratedRecordMemberAttribute>().Select(a => (a.TypeName, a.MemberName))])
            .Contains(((type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName!, member));

    private static bool IsCompilerGenerated(MethodInfo? method) => method?.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) == true;
}
