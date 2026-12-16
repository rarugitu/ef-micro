using System.Runtime.CompilerServices;
using EfMicro.ColdStart.EfMicroModel;
using Rarugitu.EfMicro;

namespace EfMicro.ColdStart;

internal static partial class Probes
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<string?> EfMicroAsync(string connectionString)
    {
        // Loads the model assembly and runs its module initializer (for EF Micro: the source generator's registrations).
        RuntimeHelpers.RunModuleConstructor(typeof(ColdStartMicroContext).Module.ModuleHandle);
        Mark("load");
        var options = new MicroContextOptionsBuilder<ColdStartMicroContext>().UseNpgsql(connectionString).Options;
        Mark("options");
        await using var db = new ColdStartMicroContext(options);
        Mark("context");

        // Forces the model build here (it would otherwise happen inside the first query), to report it separately.
        _ = db.Model;
        Mark("model");
        var id = Id;
        var row = await db.Entity050.FirstOrDefaultAsync(e => e.Id == id);
        Mark("query");
        return row?.Name;
    }
}
