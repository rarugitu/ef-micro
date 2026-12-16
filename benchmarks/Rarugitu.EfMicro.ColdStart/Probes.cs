using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dapper;
using Npgsql;

namespace EfMicro.ColdStart;

/// <summary>
/// What a child process does: configure the library, create a context and run the first query (one row by key from
/// a 100-entity model). Each probe is its own non-inlined method, so a process only loads the assemblies of the library
/// it measures (and the EF Micro and EF Core probes are in separate files, as both libraries define
/// <c>FirstOrDefaultAsync</c> on <c>IQueryable</c>). The probes use the same query: <c>Entity050</c> by key.
/// </summary>
internal static partial class Probes
{
    public const int Id = 1;

    public static readonly string[] Names = ["npgsql", "dapper", "efmicro", "efcore"];

    private static readonly Stopwatch Clock = new();
    private static double _lastMark;

    /// <summary>Phase timings of this process (name, milliseconds since the previous mark).</summary>
    public static List<(string Phase, double Ms)> Phases { get; } = [];

    public static void Start() => Clock.Start();

    /// <summary>Ends a phase; the ORM probes mark load, options, context, model and query.</summary>
    private static void Mark(string phase)
    {
        var now = Clock.Elapsed.TotalMilliseconds;
        Phases.Add((phase, now - _lastMark));
        _lastMark = now;
    }

    public static Task<string?> RunAsync(string probe, string connectionString) => probe switch
    {
        "npgsql" => NpgsqlAsync(connectionString),
        "dapper" => DapperAsync(connectionString),
        "efmicro" => EfMicroAsync(connectionString),
        "efcore" => EfCoreAsync(connectionString),
        _ => throw new ArgumentException($"Unknown probe '{probe}'. Use one of: {string.Join(", ", Names)}."),
    };

    /// <summary>Floor: raw ADO.NET (runtime start-up plus Npgsql's first connection and command).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<string?> NpgsqlAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"Name\" FROM \"Entity050\" WHERE \"Id\" = @id LIMIT 1", connection);
        command.Parameters.AddWithValue("id", Id);
        var name = (string?)await command.ExecuteScalarAsync();
        Mark("query");
        return name;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<string?> DapperAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QueryFirstOrDefaultAsync<DapperRow>(
            "SELECT \"Id\", \"Name\", \"Code\", \"Amount\", \"Quantity\", \"IsEnabled\", \"CreatedAt\", \"PreviousId\" FROM \"Entity050\" WHERE \"Id\" = @Id LIMIT 1",
            new { Id });
        Mark("query");
        return row?.Name;
    }

    /// <summary>Dapper's row type, declared here so the Dapper probe doesn't load either model assembly.</summary>
    private sealed class DapperRow
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";

        public string? Code { get; set; }

        public decimal Amount { get; set; }

        public int Quantity { get; set; }

        public bool IsEnabled { get; set; }

        public DateTime CreatedAt { get; set; }

        public int? PreviousId { get; set; }
    }
}
