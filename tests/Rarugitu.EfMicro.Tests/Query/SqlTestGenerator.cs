namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>
/// Regenerates <c>PostgreSqlQuerySqlTests</c> and <c>SqlServerQuerySqlTests</c> from <see cref="QuerySqlScenarios"/> into the
/// directory named by <c>EFMICRO_GENERATE_SQL_TESTS</c>; review the diff before adopting it.
/// </summary>
public class SqlTestGenerator
{
    [Fact(Explicit = true)]
    public void Generate()
    {
        var directory = Environment.GetEnvironmentVariable("EFMICRO_GENERATE_SQL_TESTS");
        if (directory is null)
        {
            return;
        }

        foreach (var (provider, label, create) in new (string, string, Func<LibraryContext>)[] { ("PostgreSql", "PostgreSQL", LibraryContexts.Npgsql), ("SqlServer", "SQL Server", LibraryContexts.SqlServer) })
        {
            var output = new System.Text.StringBuilder();
            output.Append("namespace Rarugitu.EfMicro.Tests.Queries;\n\n");
            output.Append("/// <summary>Exact " + label + " SQL for every query translation (generated from <see cref=\"QuerySqlScenarios\"/>, then reviewed).</summary>\n");
            output.Append("public sealed class " + provider + "QuerySqlTests\n{\n");
            output.Append("    private static void AssertSql(string scenario, string expected)\n        => Assert.Equal(expected, QuerySqlScenarios.All().Single(s => s.Name == scenario).Render(LibraryContexts." + (provider == "PostgreSql" ? "Npgsql" : "SqlServer") + "()));\n");
            foreach (var scenario in QuerySqlScenarios.All())
            {
                var sql = scenario.Render(create());
                output.Append("\n    [Fact]\n    [Trait(\"Requirement\", \"" + scenario.Requirement + "\")]\n");
                output.Append("    public void " + scenario.Name + "()\n        => AssertSql(\n            nameof(" + scenario.Name + "),\n            \"\"\"\n");
                foreach (var line in sql.Split('\n'))
                {
                    output.Append(line.Length == 0 ? string.Empty : "            " + line).Append('\n');
                }

                output.Append("            \"\"\");\n");
            }

            output.Append("}\n");
            File.WriteAllText(Path.Combine(directory, provider + "QuerySqlTests.cs"), output.ToString());
        }
    }
}
