using System.Globalization;
using System.Text;

namespace Rarugitu.EfMicro.Metadata.Conventions;

/// <summary>Applies a <see cref="NamingConvention"/> to table and column names (MAP-4).</summary>
internal static class NameRewriter
{
    public static string Rewrite(string name, NamingConvention convention)
        => convention switch
        {
            NamingConvention.SnakeCase => ToSnakeCase(name),
            NamingConvention.LowerCase => name.ToLowerInvariant(),
            _ => name,
        };

    /// <summary>
    /// <c>CustomerId</c> → <c>customer_id</c>, <c>HTMLParser</c> → <c>html_parser</c>, <c>Address_City</c> → <c>address_city</c>.
    /// Same algorithm as the EFCore.NamingConventions package, so names match what EF users already have.
    /// </summary>
    public static string ToSnakeCase(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        var builder = new StringBuilder(name.Length + Math.Min(2, name.Length / 5));
        UnicodeCategory? previousCategory = null;

        for (var currentIndex = 0; currentIndex < name.Length; currentIndex++)
        {
            var currentChar = name[currentIndex];
            if (currentChar == '_')
            {
                builder.Append('_');
                previousCategory = null;
                continue;
            }

            var currentCategory = char.GetUnicodeCategory(currentChar);
            switch (currentCategory)
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                    if (previousCategory == UnicodeCategory.SpaceSeparator
                        || previousCategory == UnicodeCategory.LowercaseLetter
                        || (previousCategory != UnicodeCategory.DecimalDigitNumber
                            && previousCategory != null
                            && currentIndex > 0
                            && currentIndex + 1 < name.Length
                            && char.IsLower(name[currentIndex + 1])))
                    {
                        builder.Append('_');
                    }

                    currentChar = char.ToLowerInvariant(currentChar);
                    break;

                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.DecimalDigitNumber:
                    if (previousCategory == UnicodeCategory.SpaceSeparator)
                    {
                        builder.Append('_');
                    }

                    break;

                default:
                    if (previousCategory != null)
                    {
                        previousCategory = UnicodeCategory.SpaceSeparator;
                    }

                    continue;
            }

            builder.Append(currentChar);
            previousCategory = currentCategory;
        }

        return builder.ToString();
    }
}
