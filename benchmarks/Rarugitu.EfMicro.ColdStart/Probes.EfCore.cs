using System.Runtime.CompilerServices;
using EfMicro.ColdStart.EfCoreModel;
using Microsoft.EntityFrameworkCore;

namespace EfMicro.ColdStart;

internal static partial class Probes
{
    /// <summary>EF Core 10 without a compiled model, no-tracking query.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<string?> EfCoreAsync(string connectionString)
    {
        // Loads the model assembly and runs its module initializer (for EF Micro: the source generator's registrations).
        RuntimeHelpers.RunModuleConstructor(typeof(ColdStartCoreContext).Module.ModuleHandle);
        Mark("load");
        var options = new DbContextOptionsBuilder<ColdStartCoreContext>().UseNpgsql(connectionString).Options;
        Mark("options");
        await using var db = new ColdStartCoreContext(options);
        Mark("context");

        // Forces the model build here (it would otherwise happen inside the first query), to report it separately.
        _ = db.Model;
        Mark("model");
        var id = Id;
        var row = await db.Entity050.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
        Mark("query");
        return row?.Name;
    }
}
