using System.Diagnostics;
using EfMicro.Benchmarks.Libraries;
using EfMicro.Benchmarks.Model;

namespace EfMicro.Benchmarks.Infrastructure;

/// <summary>Creates and seeds the schema once per run (host process), then checks that every library returns the same data.</summary>
public static class DatabaseSetup
{
    public static async Task CreateAndSeedAsync(BenchmarkProvider provider)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var connection = await provider.OpenConnectionAsync();
        foreach (var script in new[] { provider.SchemaSql, provider.SeedSql })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = script;
            command.CommandTimeout = 300;
            await command.ExecuteNonQueryAsync();
        }

        Console.WriteLine($"// Schema created and seeded ({QueryArgs.ProductCount:N0} products, {QueryArgs.BlogCount:N0} blogs, "
                          + $"{QueryArgs.BlogCount * QueryArgs.PostsPerBlog:N0} posts) in {stopwatch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// Runs every scenario once per library and compares the result with Dapper's. Prints one line per scenario; a
    /// scenario a library can't run yet (for example <see cref="NotImplementedException"/>) is reported, not hidden.
    /// Returns false when a library returns different data (a benchmark bug).
    /// </summary>
    public static async Task<bool> VerifyAsync(BenchmarkProvider provider)
    {
        var libraries = new (string Name, IDataAccess Access)[]
        {
            ("Dapper", new DapperAccess(provider)),
            ("EfMicro", new EfMicroAccess(provider)),
            ("EfCore", new EfCoreAccess(provider)),
            ("Linq2Db", new Linq2DbAccess(provider)),
        };

        var scenarios = new (string Name, Func<IDataAccess, Task<string>> Run)[]
        {
            ("Single row by key", async a => Describe(await a.GetProductAsync(4242))),
            ("100-row list", async a => string.Join(",", (await a.GetProductsAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take)).Select(Describe))),
            ("Projection to DTO", async a => string.Join(",", (await a.GetProductDtosAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take)).Select(p => $"{p.Id}:{p.Name}:{p.Price}"))),
            ("Include collection", async a => string.Join(",", (await a.GetBlogsWithPostsAsync(QueryArgs.MaxBlogId)).Select(b => $"{b.Id}[{string.Join("/", b.Posts.OrderBy(p => p.Id).Select(p => p.Id + p.Title))}]"))),
            ("Count with filter", async a => (await a.CountProductsAsync(QueryArgs.MinPrice)).ToString()),
            ("Insert 1 row", async a =>
            {
                var row = InsertedProduct.Create(1);
                await a.InsertAsync(row);
                return row.Id > 0 ? "id read back" : "id not read back";
            }),
            ("Insert 1,000 rows", async a =>
            {
                var rows = Enumerable.Range(0, QueryArgs.InsertRangeCount).Select(InsertedProduct.Create).ToList();
                await a.InsertRangeAsync(rows);
                return rows.All(r => r.Id > 0) ? "ids read back" : "ids not read back";
            }),
        };

        var ok = true;
        Console.WriteLine("// Verification (each library vs Dapper):");
        foreach (var (scenario, run) in scenarios)
        {
            string? expected = null;
            var cells = new List<string>();
            foreach (var (name, access) in libraries)
            {
                string cell;
                try
                {
                    var actual = await run(access);
                    expected ??= actual;
                    cell = actual == expected ? "OK" : (actual.StartsWith("id", StringComparison.Ordinal) ? actual : "DIFFERENT RESULT");
                    if (cell == "DIFFERENT RESULT")
                    {
                        ok = false;
                    }
                }
                catch (Exception e)
                {
                    var inner = e is AggregateException { InnerException: { } i } ? i : e;
                    cell = $"{inner.GetType().Name}: {FirstLine(inner.Message)}";
                }

                cells.Add($"{name}={cell}");
            }

            Console.WriteLine($"//   {scenario,-20} {string.Join(" | ", cells)}");
        }

        foreach (var (_, access) in libraries)
        {
            await access.DisposeAsync();
        }

        return ok;
    }

    private static string Describe(Product? p)
        => p is null ? "null" : $"{p.Id}:{p.Name}:{p.Category}:{p.Price}:{p.Stock}:{p.IsActive}:{p.CreatedAt:O}";

    private static string FirstLine(string message)
    {
        var line = message.Split('\n')[0].Trim();
        return line.Length > 140 ? line[..140] + "..." : line;
    }
}
