using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Internal;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>
/// Resolves types EF Micro reached through a member signature (navigation, complex property or <c>MicroSet&lt;T&gt;</c>
/// property) to a <see cref="Type"/> whose mapping members are known to be preserved under trimming.
/// </summary>
/// <remarks>
/// The source generator registers every entity and complex type reachable from a context through
/// <see cref="GeneratedCodeRegistry.RegisterEntity{T}"/>, whose type parameter is annotated, so for those types the
/// annotated <see cref="GeneratedEntityInfo.Type"/> is returned and no suppression is involved. Only the reflection
/// fallback (no generator, or a type the generator cannot name, such as a private nested class) goes through
/// <see cref="AssumeMappedWithoutGeneratedCode"/>: <c>MicroSet&lt;T&gt;</c>, <c>ModelBuilder.Entity&lt;T&gt;</c> and
/// <c>ComplexProperty&lt;T&gt;</c> annotate <c>T</c>, so types used through them keep their members; a trimmed app without the
/// generator must register navigation-only types through one of those APIs.
/// </remarks>
internal static class TypeDiscovery
{
    [return: DynamicallyAccessedMembers(DynamicTypes.Entity)]
    public static Type ResolveMapped(Type type)
        => GeneratedCodeRegistry.FindEntity(type)?.Type ?? AssumeMappedWithoutGeneratedCode(type);

    [UnconditionalSuppressMessage("Trimming", "IL2068", Justification = "Reflection fallback only, see the type remarks: annotated registration APIs keep the members of mapped types.")]
    [return: DynamicallyAccessedMembers(DynamicTypes.Entity)]
    private static Type AssumeMappedWithoutGeneratedCode(Type type) => type;

    /// <summary>Recognizes collection navigation shapes without reflecting over interfaces (AOT-safe).</summary>
    public static bool TryGetCollectionElementType(Type type, [NotNullWhen(true)] out Type? elementType)
    {
        elementType = null;
        if (type.IsArray)
        {
            elementType = type.GetElementType();
            return elementType is not null && elementType != typeof(byte);
        }

        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
        if (definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>)
            || definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IReadOnlyList<>)
            || definition == typeof(HashSet<>) || definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>)
            || definition == typeof(System.Collections.ObjectModel.Collection<>)
            || definition == typeof(System.Collections.ObjectModel.ObservableCollection<>))
        {
            elementType = type.GetGenericArguments()[0];
            return true;
        }

        return false;
    }
}
