using Rarugitu.EfMicro.Internal;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>
/// The accessor of a mapped member. A generated accessor is created on first use, so building a model does not create
/// the typed accessors of every type (cold start, ARCHITECTURE.md §8); the reflection fallback is created right away,
/// as before.
/// </summary>
internal sealed class LazyAccessor
{
    private readonly TypeBase _type;
    private readonly MemberEntry _member;
    private readonly GeneratedMember? _generated;
    private PropertyAccessor? _accessor;

    public LazyAccessor(TypeBase type, MemberEntry member)
    {
        _type = type;
        _member = member;
        _generated = type.Generated?.FindMember(member.Name);
        if (_generated is null)
        {
            _accessor = type.CreateAccessor(member);
        }
    }

    /// <summary>Whether the member can be set, without creating a generated accessor.</summary>
    public bool CanSet => _generated?.CanSet ?? _accessor!.CanSet;

    public PropertyAccessor Accessor
    {
        get
        {
            if (_accessor is { } accessor)
            {
                return accessor;
            }

            var created = _type.CreateAccessor(_member);
            return Interlocked.CompareExchange(ref _accessor, created, null) ?? created;
        }
    }
}
