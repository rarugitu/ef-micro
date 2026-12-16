using Microsoft.CodeAnalysis;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>
    /// EF Micro source generator. Emits per-entity accessors, constructor bindings, discovered
    /// <c>IEntityTypeConfiguration&lt;T&gt;</c> instances and <c>MicroSet</c> initializers that register with
    /// <c>Rarugitu.EfMicro.Internal.GeneratedCodeRegistry</c> (ARCHITECTURE.md §8).
    /// </summary>
    /// <remarks>Phase 1: the pipeline is intentionally empty; the runtime falls back to trim-safe reflection.</remarks>
    [Generator(LanguageNames.CSharp)]
    public sealed class MicroSourceGenerator : IIncrementalGenerator
    {
        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
        }
    }
}
