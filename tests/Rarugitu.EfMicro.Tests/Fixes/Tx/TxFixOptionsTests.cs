using Microsoft.Extensions.DependencyInjection;

namespace Rarugitu.EfMicro.Tests.Fixes.Tx;

/// <summary>A-1: options built for another context type are rejected by the context constructor (as in EF Core).</summary>
public class TxFixOptionsTests
{
    [Fact]
    public void A_context_taking_non_generic_options_rejects_options_registered_for_another_context()
    {
        var services = new ServiceCollection();
        services.AddMicroContext<TxFixFirstDb>(o => o.UseNpgsql("Host=unused"));
        services.AddMicroContext<TxFixSecondDb>(o => o.UseSqlServer("Server=unused"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<TxFixFirstDb>());
        var error = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<TxFixSecondDb>());

        Assert.Contains("'TxFixFirstDb'", error.Message);
        Assert.Contains("MicroContextOptions<TxFixSecondDb>", error.Message);
    }

    [Fact]
    public void Options_for_another_context_type_are_rejected()
    {
        var options = new MicroContextOptionsBuilder<TxFixFirstDb>().UseNpgsql("Host=unused").Options;

        Assert.Throws<InvalidOperationException>(() => new TxFixSecondDb(options));
    }

    [Fact]
    public void Non_generic_options_and_options_of_a_base_context_are_accepted()
    {
        using var plain = new TxFixSecondDb(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        using var derived = new TxFixDerivedDb(new MicroContextOptionsBuilder<TxFixFirstDb>().UseNpgsql("Host=unused").Options);
        using var own = new TxFixFirstDb(new MicroContextOptionsBuilder<TxFixFirstDb>().UseNpgsql("Host=unused").Options);

        Assert.Equal("PostgreSql", derived.Options.Provider!.Name);
    }
}

public class TxFixFirstDb(MicroContextOptions<TxFixFirstDb> options) : MicroContext(options);

public sealed class TxFixDerivedDb(MicroContextOptions<TxFixFirstDb> options) : TxFixFirstDb(options);

/// <summary>Takes non-generic options, the shape A-1 is about.</summary>
public sealed class TxFixSecondDb(MicroContextOptions options) : MicroContext(options);
