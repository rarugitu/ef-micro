using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Metadata.Conventions;

namespace Rarugitu.EfMicro.Storage;

/// <summary>What is known about a value when looking up its mapping.</summary>
[Experimental("EFMICRO001")]
public readonly record struct TypeMappingInfo(
    Type ClrType,
    string? StoreTypeName = null,
    int? Size = null,
    int? Precision = null,
    int? Scale = null,
    bool? IsUnicode = null,
    bool IsRowVersion = false,
    bool IsKey = false);

/// <summary>
/// Finds the <see cref="TypeMapping"/> for a CLR type and facets (MAP-9). Providers implement <see cref="FindMappingCore"/>
/// for the provider-native types; enums and nullable types are handled here.
/// </summary>
[Experimental("EFMICRO001")]
public abstract class TypeMappingSource
{
    // Keyed by the CLR type alone when the lookup has no facets (most lookups), otherwise by the boxed info. A dictionary
    // keyed by a reference type uses the framework's precompiled code; one keyed by TypeMappingInfo would be JIT-compiled
    // when the first model is built (cold start, PRD §9).
    private readonly ConcurrentDictionary<object, TypeMapping?> _cache = new();

    /// <summary>Finds the default mapping for a CLR type, or <see langword="null"/> when it cannot be mapped.</summary>
    public TypeMapping? FindMapping(Type clrType) => FindMapping(new TypeMappingInfo(clrType));

    /// <summary>Finds the mapping for a CLR type and facets, or <see langword="null"/> when it cannot be mapped.</summary>
    public TypeMapping? FindMapping(in TypeMappingInfo info)
    {
        var type = Nullable.GetUnderlyingType(info.ClrType) ?? info.ClrType;
        var normalized = info with { ClrType = type };
        object key = normalized == new TypeMappingInfo(type) ? type : normalized;
        if (_cache.TryGetValue(key, out var mapping))
        {
            return mapping;
        }

        return _cache.GetOrAdd(key, Resolve(normalized));
    }

    /// <summary>Gets the mapping for a CLR type, or throws an actionable exception.</summary>
    public TypeMapping GetMapping(Type clrType)
        => FindMapping(clrType)
           ?? throw new InvalidOperationException(
               $"EF Micro: no type mapping exists for CLR type '{clrType.Name}'. Configure a value converter for it (HasConversion, or ConfigureConventions + Properties<T>().HaveConversion).");

    private TypeMapping? Resolve(TypeMappingInfo info)
    {
        if (info.ClrType.IsEnum)
        {
            var underlying = Enum.GetUnderlyingType(info.ClrType);
            return FindMapping(info with { ClrType = underlying })?.WithConverter(RuntimeConverters.EnumToUnderlying(info.ClrType));
        }

        return FindMappingCore(info);
    }

    /// <summary>Finds a mapping for a non-nullable, non-enum CLR type.</summary>
    protected abstract TypeMapping? FindMappingCore(in TypeMappingInfo info);

    /// <summary>Helper for providers: maps a CLR type the provider cannot store natively through a wider type.</summary>
    protected TypeMapping? MapThrough(in TypeMappingInfo info, Type providerType)
        => FindMapping(info with { ClrType = providerType })?.WithConverter(RuntimeConverters.Casting(info.ClrType, providerType));
}
