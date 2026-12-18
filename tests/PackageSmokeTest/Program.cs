using Npgsql;
using Rarugitu.EfMicro;

// Exercises the installed packages end to end: model built from generated code, LINQ translation, insert, query.
var connectionString = Environment.GetEnvironmentVariable("EFMICRO_PG_CONNECTION")
    ?? throw new InvalidOperationException("Set EFMICRO_PG_CONNECTION.");

await using (var setup = new NpgsqlConnection(connectionString))
{
    await setup.OpenAsync();
    await using var create = new NpgsqlCommand(
        "DROP TABLE IF EXISTS smoke_books; CREATE TABLE smoke_books (id serial PRIMARY KEY, title text NOT NULL, pages int NOT NULL);",
        setup);
    await create.ExecuteNonQueryAsync();
}

var options = new MicroContextOptionsBuilder<SmokeDb>().UseNpgsql(connectionString).UseSnakeCaseNamingConvention().Options;
await using var db = new SmokeDb(options);

await db.Books.InsertRangeAsync([new Book { Title = "Short", Pages = 90 }, new Book { Title = "Long", Pages = 900 }]);
var titles = await db.Books.Where(b => b.Pages > 100).OrderBy(b => b.Title).Select(b => b.Title).ToListAsync();

if (titles is not ["Long"])
{
    Console.Error.WriteLine($"Unexpected result: [{string.Join(", ", titles)}]");
    return 1;
}

// The core package brings the EfMicroAllowClientEvaluation property: EFM1012 is a warning, also where warnings are errors,
// and the published app allows the query.
var shouted = await db.Books.Where(b => b.Pages > 100).Select(b => Text.Shout(b.Title)).ToListAsync();
if (shouted is not ["LONG!"])
{
    Console.Error.WriteLine($"Unexpected result of client evaluation: [{string.Join(", ", shouted)}]");
    return 1;
}

Console.WriteLine("Package smoke test passed.");
return 0;

public static class Text
{
    public static string Shout(string value) => value.ToUpperInvariant() + "!";
}

public sealed class SmokeDb(MicroContextOptions<SmokeDb> options) : MicroContext(options)
{
    public MicroSet<Book> Books => Set<Book>();
}

[System.ComponentModel.DataAnnotations.Schema.Table("smoke_books")]
public sealed class Book
{
    public int Id { get; set; }
    public required string Title { get; set; }
    public int Pages { get; set; }
}
