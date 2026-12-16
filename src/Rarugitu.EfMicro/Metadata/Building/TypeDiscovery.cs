using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Infrastructure;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>
/// The single place where EF Micro's reflection fallback treats a type it reached through a member signature
/// (navigation, complex property or <c>MicroSet&lt;T&gt;</c> property) as having its mapping members preserved.
/// </summary>
/// <remarks>
/// <c>MicroSet&lt;T&gt;</c>, <c>ModelBuilder.Entity&lt;T&gt;</c> and <c>ComplexProperty&lt;T&gt;</c> annotate <c>T</c>, so types used
/// through them keep their members. Types reached only through a navigation or a <c>[ComplexType]</c> property are covered
/// by the source generator, which emits accessors for every reachable type (ARCHITECTURE.md §8). Without the generator,
/// a trimmed app must register such types through one of the annotated APIs.
/// </remarks>
internal static class TypeDiscovery
{
    [UnconditionalSuppressMessage("Trimming", "IL2068", Justification = "See the type remarks: annotated registration APIs or generated code keep the members of mapped types.")]
    [return: DynamicallyAccessedMembers(DynamicTypes.Entity)]
    public static Type AssumeMapped(Type type) => type;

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
