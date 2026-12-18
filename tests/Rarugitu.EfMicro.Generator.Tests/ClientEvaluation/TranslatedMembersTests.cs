using System.Reflection;
using System.Text;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.ClientEvaluation;

/// <summary>
/// EFM1012 knows which members have a SQL translation from a list (<see cref="Translations"/>), because an analyzer cannot
/// ask the providers. These tests compare the list with what both providers do, for every public member of the types they
/// translate, so that a translation added to a provider and not to the list fails here instead of in a user's build.
/// </summary>
public sealed class TranslatedMembersTests
{
    private static readonly Type[] Types =
    [
        typeof(string), typeof(Math), typeof(MathF), typeof(decimal), typeof(int), typeof(long), typeof(double), typeof(bool), typeof(char), typeof(Guid), typeof(Convert),
        typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Enum), typeof(object),
    ];

    // A column of each type, and the arguments that are written as literals.
    private static readonly Dictionary<Type, (string Column, string Argument)> Values = new()
    {
        [typeof(string)] = ("c.Name", "\"a\""),
        [typeof(object)] = ("((object)c.Name)", "((object)\"a\")"),
        [typeof(int)] = ("c.Count", "1"),
        [typeof(long)] = ("c.Long", "1L"),
        [typeof(short)] = ("c.Short", "(short)1"),
        [typeof(double)] = ("c.Double", "1.5"),
        [typeof(float)] = ("c.Float", "1.5f"),
        [typeof(decimal)] = ("c.Price", "1.5m"),
        [typeof(bool)] = ("c.Flag", "true"),
        [typeof(char)] = ("c.Letter", "'a'"),
        [typeof(Guid)] = ("c.Key", "Guid.Empty"),
        [typeof(DateTime)] = ("c.At", "DateTime.UnixEpoch"),
        [typeof(DateTimeOffset)] = ("c.Moment", "DateTimeOffset.UnixEpoch"),
        [typeof(DateOnly)] = ("c.Day", "DateOnly.MinValue"),
        [typeof(TimeOnly)] = ("c.Time", "TimeOnly.MinValue"),
        [typeof(TimeSpan)] = ("c.Took", "TimeSpan.Zero"),
        [typeof(Enum)] = ("c.Status", "Status.Paid"),
        [typeof(char[])] = ("", "new[] { 'a', 'b' }"),
        [typeof(StringComparison)] = ("", "StringComparison.Ordinal"),
        [typeof(MidpointRounding)] = ("", "MidpointRounding.ToEven"),
        [typeof(IFormatProvider)] = ("", "System.Globalization.CultureInfo.InvariantCulture"),
    };

    [Fact]
    public async Task The_analyzer_and_both_providers_agree_on_every_member()
    {
        var members = Types.SelectMany(Calls).Distinct().ToList();
        Assert.True(members.Count > 400, $"only {members.Count} members");

        var differences = new StringBuilder();
        foreach (var result in await ClientEvaluationHarness.RunAsync(members))
        {
            // A translation that only one provider has counts as translated: the run-time check knows the provider.
            if (result.IsReported != (result.PostgreSql.IsRejected && result.SqlServer.IsRejected))
            {
                differences.AppendLine($"{result.Code}: {(result.IsReported ? "reported" : "not reported")}, PostgreSQL {result.PostgreSql}, SQL Server {result.SqlServer}");
            }
        }

        Assert.True(differences.Length == 0, differences.ToString());
    }

    private static IEnumerable<string> Calls(Type type)
    {
        var column = Values.TryGetValue(type, out var value) ? value.Column : null;
        var name = type == typeof(string) ? "string" : type == typeof(object) ? "object" : type.Name;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            yield return property.GetIndexParameters().Length == 0 ? $"{column}.{property.Name}" : $"{column}[0]";
        }

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var parameters = method.GetParameters();
            if (method.IsSpecialName || method.IsGenericMethod || method.ReturnType == typeof(void) || method.ReturnType.IsByRef || method.ReturnType.IsByRefLike
                || method.IsDefined(typeof(ObsoleteAttribute)) || parameters.Any(p => p.ParameterType.IsByRef || !Values.ContainsKey(p.ParameterType))
                || (method.IsStatic && parameters.Length == 0))
            {
                continue;
            }

            // A static method reads the column through its first argument.
            var arguments = parameters.Select((p, i) => method.IsStatic && i == 0 && Values[p.ParameterType].Column.Length > 0 ? Values[p.ParameterType].Column : Values[p.ParameterType].Argument);
            yield return $"{(method.IsStatic ? name : column)}.{method.Name}({string.Join(", ", arguments)})";
        }
    }
}
