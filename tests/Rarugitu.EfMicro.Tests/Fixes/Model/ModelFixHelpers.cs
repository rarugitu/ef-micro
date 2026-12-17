namespace Rarugitu.EfMicro.Tests.Fixes.Model;

internal static class ModelFixHelpers
{
    public static MicroContextOptions Options(bool postgres = false)
    {
        var builder = new MicroContextOptionsBuilder();
        return postgres ? builder.UseNpgsql("Host=unused").Options : builder.UseSqlServer("Server=unused").Options;
    }

    /// <summary>The model validation message of a context whose model is invalid.</summary>
    public static string ModelError<TContext>(Func<MicroContextOptions, TContext> create, bool postgres = false)
        where TContext : MicroContext
    {
        using var context = create(Options(postgres));
        return Assert.Throws<InvalidOperationException>(() => context.Model).Message;
    }
}
