using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Building;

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

    /// <summary>The model <paramref name="configure"/> gives, without a context class (models are cached per class).</summary>
    public static IModel BuildModel(Action<ModelBuilder> configure, Action<ModelConfigurationBuilder>? conventions = null, bool postgres = false)
    {
        var provider = Options(postgres).Provider!;
        var model = new Metadata.Building.Model(provider.TypeMappings, "Test");
        conventions?.Invoke(new ModelConfigurationBuilder(model));
        configure(new ModelBuilder(model));
        ModelFinalizer.FinalizeModel(model, provider);
        return model;
    }

    public static string ModelError(Action<ModelBuilder> configure, Action<ModelConfigurationBuilder>? conventions = null)
        => Assert.Throws<InvalidOperationException>(() => BuildModel(configure, conventions)).Message;
}
