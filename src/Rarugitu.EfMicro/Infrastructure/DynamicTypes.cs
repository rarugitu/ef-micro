using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Infrastructure;

/// <summary>
/// The member sets EF Micro reads through reflection when generated code is not available (ARCHITECTURE.md §8).
/// Annotating type parameters with these keeps the members alive under trimming and NativeAOT.
/// </summary>
internal static class DynamicTypes
{
    /// <summary>Members needed to map an entity or complex type: constructors, properties and backing fields.</summary>
    public const DynamicallyAccessedMemberTypes Entity =
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.NonPublicProperties
        | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.NonPublicFields;

    /// <summary>Members needed on a context type: its <c>MicroSet&lt;T&gt;</c> properties and their backing fields.</summary>
    public const DynamicallyAccessedMemberTypes Context =
        DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.NonPublicProperties
        | DynamicallyAccessedMemberTypes.NonPublicFields;
}
