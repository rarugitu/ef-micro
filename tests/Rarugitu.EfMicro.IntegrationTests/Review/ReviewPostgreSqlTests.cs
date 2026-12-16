using Npgsql;
using Rarugitu.EfMicro.Metadata;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Review;

// Independent review: reproductions of bugs found on PostgreSQL. Every test compares the database result with what
// the same LINQ query returns over the seed data in memory (C# semantics, QRY-7), so a failing test is a finding.

public class RvItem
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public int? Pages { get; set; }

    public bool? Flag { get; set; }

    /// <summary>Stored as an int through a bool → int converter (VAL-4/VAL-5).</summary>
    public bool IsVip { get; set; }

    public bool IsActive { get; set; }

    public double? Rating { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>Stored as text through an enum → string converter.</summary>
    public RvStatus Status { get; set; }
}

public enum RvStatus
{
    Pending,
    Paid,
    Shipped,
}

public sealed class ReviewContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<RvItem> RvItems { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
            {
        modelBuilder.Entity<RvItem>().Property(i => i.IsVip).HasConversion(new ValueConverter<bool, int>(v => v ? 1 : 0, v => v == 1));
        modelBuilder.Entity<RvItem>().Property(i => i.Status).HasConversion<string>();
    }
}

public sealed class ReviewPostgreSqlFixture : IAsyncLifetime
{
    public static readonly RvItem[] Seed =
    [
        new() { Id = 1, Name = "a", Pages = null, Flag = null, IsVip = true, IsActive = true, Rating = 1, CreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = RvStatus.Pending },
        new() { Id = 2, Name = "b", Pages = 1, Flag = false, IsVip = false, IsActive = true, Rating = 2, CreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = RvStatus.Paid },
        new() { Id = 3, Name = "c", Pages = 5, Flag = true, IsVip = true, IsActive = false, Rating = null, CreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = RvStatus.Shipped },
    ];

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await DataSource.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE "RvItems" (
                "Id" integer PRIMARY KEY,
                "Name" text NOT NULL,
                "Pages" integer NULL,
                "Flag" boolean NULL,
                "IsVip" integer NOT NULL,
                "IsActive" boolean NOT NULL,
                "Rating" double precision NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "Status" text NOT NULL
            );
            INSERT INTO "RvItems" VALUES
                (1, 'a', NULL, NULL, 1, TRUE, 1, '2020-01-01T00:00:00Z', 'Pending'),
                (2, 'b', 1, FALSE, 0, TRUE, 2, '2020-01-01T00:00:00Z', 'Paid'),
                (3, 'c', 5, TRUE, 1, FALSE, NULL, '2020-01-01T00:00:00Z', 'Shipped');
            """;
        await command.ExecuteNonQueryAsync();
    }

    public ReviewContext CreateContext() => new(new MicroContextOptionsBuilder<ReviewContext>().UseNpgsql(DataSource).Options);

    public async ValueTask DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }
}

public class ReviewPostgreSqlTests(ReviewPostgreSqlFixture fixture) : IClassFixture<ReviewPostgreSqlFixture>
{
    private static IQueryable<RvItem> Expected => ReviewPostgreSqlFixture.Seed.AsQueryable();

    // ---------------------------------------------------------------- security

    /// <summary>
    /// TagWith renders "-- " + each '\n'-separated line. PostgreSQL ends a "--" comment at '\r' too, so a tag holding a
    /// bare carriage return injects SQL text (PRD §9 Security: "EF Micro never builds SQL text from values").
    /// </summary>
    [Fact]
    public async Task Review_TagWith_carriage_return_escapes_the_comment()
    {
        await using var db = fixture.CreateContext();
        var tagFromUserInput = "request by user x\rSELECT 42 UNION ALL";

        var count = await db.RvItems.TagWith(tagFromUserInput).CountAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, count); // actual: 42 (the injected SELECT runs)
    }

    // ---------------------------------------------------------------- null semantics / boolean translation (QRY-7)

    [Fact]
    public async Task Review_Pg_OrderBy_nullable_comparison_sorts_null_as_true()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.OrderBy(i => i.Pages > 3).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.OrderBy(i => i.Pages > 3).ThenBy(i => i.Id).Select(i => i.Id).ToList(), actual); // [1,2,3] vs [2,3,1]
    }

    [Fact]
    public async Task Review_Pg_GroupBy_nullable_comparison_returns_duplicate_keys()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.GroupBy(i => i.Pages > 3).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(TestContext.Current.CancellationToken);

        var expected = Expected.GroupBy(i => i.Pages > 3).Select(g => new { g.Key, Count = g.Count() }).ToList();
        Assert.Equal(expected.OrderBy(x => x.Key), actual.OrderBy(x => x.Key)); // DB: (false,1),(false,1),(true,1)
    }

    [Fact]
    public async Task Review_Pg_Comparing_two_predicates_with_a_nullable_operand()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.Where(i => (i.Id > 1) == (i.Pages > 3)).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.Where(i => (i.Id > 1) == (i.Pages > 3)).Select(i => i.Id).ToList(), actual.Order().ToList());
    }

    [Fact]
    public async Task Review_Pg_Predicates_not_equal_with_a_nullable_operand()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.Where(i => (i.Id > 1) != (i.Pages > 3)).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.Where(i => (i.Id > 1) != (i.Pages > 3)).Select(i => i.Id).ToList(), actual.Order().ToList()); // [2] vs [1,2]
    }

    [Fact]
    public async Task Review_Pg_Xor_of_bools()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.Where(i => i.IsActive ^ (i.Id > 1)).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.Where(i => i.IsActive ^ (i.Id > 1)).Select(i => i.Id).ToList(), actual.Order().ToList());
    }

    [Fact]
    public async Task Review_Pg_Not_of_nullable_bool_in_projection()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.OrderBy(i => i.Id).Select(i => !i.Flag).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.OrderBy(i => i.Id).Select(i => !i.Flag).ToList(), actual); // [null,true,false]
    }

    [Fact]
    public async Task Review_Pg_Not_of_nullable_bool_Value_in_where()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.Where(i => !i.Flag!.Value).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([2], actual); // EF Core: NOT "Flag"; EF Micro renders ~"Flag" OR "Flag" IS NULL
    }

    [Fact]
    public async Task Review_Pg_Projected_comparison_read_through_a_subquery()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.OrderBy(i => i.Id).Select(i => new { i.Id, Big = i.Pages > 3 }).Take(10).Where(x => x.Id > 0)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.OrderBy(i => i.Id).Select(i => new { i.Id, Big = i.Pages > 3 }).ToList(), actual);
    }

    /// <summary>VAL-5: a converted bool (int column) compared with a bool column or predicate.</summary>
    [Fact]
    public async Task Review_Pg_Converted_bool_compared_with_bool_column()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.Where(i => i.IsVip == i.IsActive).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([1], actual);
    }

    [Fact]
    public async Task Review_NaN_constant_renders_invalid_sql()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.CountAsync(i => i.Rating != double.NaN, TestContext.Current.CancellationToken);

        Assert.Equal(3, actual);
    }

    /// <summary>AddDays(double) casts the days to int: PostgreSQL rounds (1.4 → 1, 1.6 → 2), SQL Server truncates; C# keeps the fraction.</summary>
    [Fact]
    public async Task Review_Pg_AddDays_drops_fractional_days()
    {
        await using var db = fixture.CreateContext();
        var days = 1.4;
        var limit = new DateTime(2020, 1, 2, 5, 0, 0, DateTimeKind.Utc);

        var actual = await db.RvItems.CountAsync(i => i.CreatedAt.AddDays(days) < limit, TestContext.Current.CancellationToken);

        Assert.Equal(Expected.Count(i => i.CreatedAt.AddDays(days) < limit), actual); // 0 vs 3
    }

    // ---------------------------------------------------------------- value converters (VAL-5)

    /// <summary>
    /// A conditional of converted enum values loses the column's converter: the CASE renders the enum's numeric value
    /// (THEN 2 / an int parameter). PostgreSQL rejects it; on SQL Server the same SQL compares/writes '2' into an
    /// nvarchar column (see Review_SqlServer_ExecuteUpdate_conditional_converted_enum_writes_numbers).
    /// </summary>
    [Fact]
    public async Task Review_Conditional_of_converted_enum_values_in_where()
    {
        await using var db = fixture.CreateContext();
        var fallback = RvStatus.Paid;

        var actual = await db.RvItems.Where(i => (i.IsActive ? RvStatus.Pending : fallback) == i.Status).Select(i => i.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Expected.Where(i => (i.IsActive ? RvStatus.Pending : fallback) == i.Status).Select(i => i.Id).ToList(), actual);
    }

    /// <summary>
    /// Ordering comparisons of an enum stored as a string would compare the names alphabetically ('Paid' &lt; 'Pending'),
    /// not the enum values. EF Micro rejects them with a translation error (QRY-8) rather than returning wrong rows.
    /// (Changed from expecting [2, 3]: the database cannot order text-stored enums by value, and the agreed fix is a
    /// clear error with a hint, not a silent name comparison.)
    /// </summary>
    [Fact]
    public async Task Review_Greater_than_on_enum_stored_as_string_compares_names()
    {
        await using var db = fixture.CreateContext();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.RvItems.Where(i => i.Status > RvStatus.Pending).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Contains("stored as text", error.Message);
        Assert.Contains("Contains", error.Message);
    }

    // ---------------------------------------------------------------- set operations

    /// <summary>
    /// The constant members of a set operation's projection are not selected from the combined rows: the outer SELECT
    /// keeps only the columns, and the constant is shaped on the client from the first branch, so every row gets "first".
    /// </summary>
    [Fact]
    public async Task Review_Union_with_different_constants_in_projection()
    {
        await using var db = fixture.CreateContext();

        var actual = await db.RvItems.Where(i => i.Id == 1).Select(i => new { i.Id, Kind = "first" })
            .Concat(db.RvItems.Where(i => i.Id == 2).Select(i => new { i.Id, Kind = "second" }))
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([new { Id = 1, Kind = "first" }, new { Id = 2, Kind = "second" }], actual.OrderBy(x => x.Id));
    }

    // ---------------------------------------------------------------- connections

    /// <summary>
    /// ConnectionManager.LeaseAsync/Lease enter the concurrency guard and then call GetConnection, which throws for a
    /// completed external transaction (SqlClient sets SqlTransaction.Connection to null after Commit/Rollback). The
    /// guard is never exited: the context stays "busy" forever, also after UseTransaction(null). The wrapper below
    /// reproduces SqlClient's behavior on PostgreSQL.
    /// </summary>
    [Fact]
    public async Task Review_Completed_external_transaction_leaks_the_concurrency_guard()
    {
        await using var connection = fixture.DataSource.CreateConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var db = new ReviewContext(new MicroContextOptionsBuilder<ReviewContext>().UseNpgsql(connection).Options);
        await using (var transaction = new SqlClientLikeTransaction(await connection.BeginTransactionAsync(TestContext.Current.CancellationToken)))
        {
            db.UseTransaction(transaction);
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.RvItems.CountAsync(TestContext.Current.CancellationToken));
        }

        db.UseTransaction(null);

        Assert.Equal(3, await db.RvItems.CountAsync(TestContext.Current.CancellationToken)); // throws: "A second operation was started..."
    }

    /// <summary>Like SqlTransaction: Connection is null once the transaction completed.</summary>
    private sealed class SqlClientLikeTransaction(System.Data.Common.DbTransaction inner) : System.Data.Common.DbTransaction
    {
        private bool _completed;

        public override System.Data.IsolationLevel IsolationLevel => inner.IsolationLevel;

        protected override System.Data.Common.DbConnection? DbConnection => _completed ? null : inner.Connection;

        public override void Commit()
        {
            inner.Commit();
            _completed = true;
        }

        public override void Rollback()
        {
            inner.Rollback();
            _completed = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
