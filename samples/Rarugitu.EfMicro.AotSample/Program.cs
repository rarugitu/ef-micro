using Rarugitu.EfMicro;

// NativeAOT smoke test (ARCHITECTURE.md §9). Publishes with PublishAot=true and zero warnings.
// Without EFMICRO_PG_CONNECTION it builds the model and renders SQL only; with it, it also runs the
// implemented slice against PostgreSQL. Exit code 0 = pass.
var connectionString = Environment.GetEnvironmentVariable("EFMICRO_PG_CONNECTION");

await using var db = new SampleContext(connectionString ?? "Host=localhost;Database=efmicro_sample");

// Note: comparing decimals in a LINQ lambda fails under NativeAOT when the C# compiler builds the expression tree
// (the decimal operator methods are not reflectable); the generator's query interceptors will remove that limit.
var minId = 0;
var query = db.Products.Where(p => p.Id > minId && p.IsActive).OrderBy(p => p.Name).Skip(0).Take(10);
Console.WriteLine(query.ToQueryString());

if (connectionString is null)
{
    Console.WriteLine("EFMICRO_PG_CONNECTION not set; skipped database checks.");
    return 0;
}

var product = new Product { Name = "AOT sample " + Guid.NewGuid().ToString("N")[..8], Price = 12.5m, IsActive = true };
await db.Products.InsertAsync(product);
Check(product.Id > 0, "identity read back");

var loaded = await db.Products.FirstOrDefaultAsync(p => p.Id == product.Id);
Check(loaded is { Name: var name } && name == product.Name, "query by key");
Check(await db.Products.CountAsync(p => p.Id == product.Id) == 1, "count");
Check((await query.ToListAsync()).Count <= 10, "paging");

Console.WriteLine("AOT sample passed.");
return 0;

static void Check(bool condition, string what)
{
    if (!condition)
    {
        Console.Error.WriteLine("FAILED: " + what);
        Environment.Exit(1);
    }
}

internal sealed class SampleContext(string connectionString) : MicroContext
{
    public MicroSet<Product> Products { get; init; } = null!;

    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
}

internal sealed class Product
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public decimal Price { get; set; }

    public bool IsActive { get; set; }
}
