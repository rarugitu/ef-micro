using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Rarugitu.EfMicro.Storage;

/// <summary>
/// A store type name split into its base name and facets, so providers can pick the mapping from a configured column
/// type (<c>HasColumnType</c>, <c>[Column(TypeName)]</c>, S-3): <c>decimal(19, 4)</c> is <c>decimal</c> with 19 and 4,
/// <c>VARCHAR(MAX)</c> is <c>varchar</c> with <see cref="IsMax"/>, <c>timestamp(3) without time zone</c> is
/// <c>timestamp without time zone</c> with 3.
/// </summary>
/// <param name="BaseName">The name without facets, lower case, with single spaces.</param>
/// <param name="Size">The first facet: the length of a character or binary type, the precision of a numeric type, or the fractional-seconds precision of a date/time type.</param>
/// <param name="Scale">The second facet: the scale of a numeric type.</param>
/// <param name="IsMax">Whether the first facet is <c>max</c>.</param>
[Experimental("EFMICRO001")]
public readonly record struct StoreTypeName(string BaseName, int? Size = null, int? Scale = null, bool IsMax = false)
{
    /// <summary>Parses a store type name; facets that are not numbers (or <c>max</c>) are ignored.</summary>
    public static StoreTypeName Parse(string storeType)
    {
        ArgumentNullException.ThrowIfNull(storeType);
        var open = storeType.IndexOf('(', StringComparison.Ordinal);
        var close = open < 0 ? -1 : storeType.IndexOf(')', open + 1);
        if (open < 0 || close < 0)
        {
            return new StoreTypeName(Normalize(storeType));
        }

        var baseName = Normalize(storeType[..open] + " " + storeType[(close + 1)..]);
        var facets = storeType[(open + 1)..close].Split(',', StringSplitOptions.TrimEntries);
        int? size = null;
        int? scale = null;
        var isMax = false;
        if (facets[0].Equals("max", StringComparison.OrdinalIgnoreCase))
        {
            isMax = true;
        }
        else if (int.TryParse(facets[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first))
        {
            size = first;
        }

        if (facets.Length > 1 && int.TryParse(facets[1], NumberStyles.None, CultureInfo.InvariantCulture, out var second))
        {
            scale = second;
        }

        return new StoreTypeName(baseName, size, scale, isMax);
    }

    private static string Normalize(string name)
        => string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToLowerInvariant();
}
