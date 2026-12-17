using Rarugitu.EfMicro.Providers;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>Cross-cutting model checks with actionable messages (MAP-11). Provider-specific checks run last.</summary>
internal static class ModelValidator
{
    public static void Validate(Model model, DatabaseProvider provider, List<string> errors)
    {
        foreach (var entityType in model.EntityTypeList)
        {
            ValidateNames(entityType, errors);
            ValidateOptionalComplexProperties(entityType, errors);

            // Column names are compared as the database compares identifiers (M-12): "id" and "ID" are two columns on
            // PostgreSQL (quoted identifiers are case-sensitive) and one on SQL Server.
            var columns = new Dictionary<string, Property>(provider.IdentifierComparer);
            foreach (var property in entityType.ColumnPropertyList)
            {
                if (property.ColumnName.Length > 0 && !columns.TryAdd(property.ColumnName, property))
                {
                    errors.Add($"The properties '{columns[property.ColumnName].DisplayName}' and '{property.DisplayName}' are both mapped to column '{property.ColumnName}' of '{entityType.TableName}'.");
                }

                ValidateFacets(property, errors);

                if (property.ComplexPath.Count > 0 && property.ValueGenerated != ValueGenerated.Never && !property.IsClientGenerated)
                {
                    errors.Add($"The property '{property.DisplayName}' is inside a complex type and is configured as database-generated. Generated values are supported only on entity-level properties.");
                }

                if (property.ComplexPath.Count > 0 && property.IsConcurrencyToken)
                {
                    errors.Add($"The concurrency token '{property.DisplayName}' is inside a complex type. Declare it on the entity type.");
                }
            }

            if (entityType.IsKeyless && entityType.ColumnPropertyList.Any(p => p.IsConcurrencyToken))
            {
                errors.Add($"The keyless entity type '{entityType.DisplayName}' has a concurrency token. Keyless types are read-only (MAP-8).");
            }

            if (entityType.IsView && entityType.TriggerList.Count > 0)
            {
                errors.Add($"The entity type '{entityType.DisplayName}' is mapped to a view and cannot declare triggers.");
            }

            if (entityType.ColumnPropertyList.Count == 0)
            {
                errors.Add($"The entity type '{entityType.DisplayName}' has no mapped properties.");
            }

            ValidateCollectionNavigations(entityType, errors);
        }

        provider.ValidateModel(model, errors);
    }

    /// <summary>
    /// Include fills a collection navigation in place, or replaces it (M-2). A navigation whose declared type cannot be
    /// added to (an array or a read-only interface) must therefore be replaceable: a setter, an init accessor or a backing
    /// field. Otherwise loading it would fail at run time.
    /// </summary>
    private static void ValidateCollectionNavigations(EntityType entityType, List<string> errors)
    {
        foreach (var navigation in entityType.NavigationList)
        {
            if (!navigation.IsCollection || CanBeAddedTo(navigation.ClrType) || navigation.FieldInfo is not null || navigation.Accessor.CanSet)
            {
                continue;
            }

            var element = ModelFinalizer.TypeName(navigation.TargetEntityType.ClrType);
            errors.Add(
                $"The collection navigation '{navigation}' of type '{ModelFinalizer.TypeName(navigation.ClrType)}' cannot be loaded: that type cannot be added to, "
                + $"and the property has no setter or backing field to replace it. Add a setter (it can be private), back it with a field named "
                + $"'_{char.ToLowerInvariant(navigation.Name[0])}{navigation.Name[1..]}', or declare it as ICollection<{element}> or List<{element}>.");
        }
    }

    /// <summary>Whether a collection of the declared type can be added to: list, set and object-model collection types.</summary>
    private static bool CanBeAddedTo(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>)
               || definition == typeof(HashSet<>) || definition == typeof(ISet<>)
               || definition == typeof(System.Collections.ObjectModel.Collection<>) || definition == typeof(System.Collections.ObjectModel.ObservableCollection<>);
    }

    /// <summary>
    /// An optional complex value is read back as <see langword="null"/> when all its columns are NULL, so its type needs a
    /// member that is never NULL (as in EF Core, M-12); otherwise an instance whose members are all null would be stored
    /// and read back as no instance.
    /// </summary>
    private static void ValidateOptionalComplexProperties(TypeBase type, List<string> errors)
    {
        foreach (var complex in type.ComplexPropertyList)
        {
            if (complex.IsNullable && !HasRequiredMember(complex.ComplexTypeInternal))
            {
                errors.Add(
                    $"The optional complex property '{type.DisplayName}.{complex.Name}' has only nullable members, so an instance whose members are all null "
                    + "would be read back as null (an optional complex value with all columns NULL is no value). Make one of its members required "
                    + "(a non-nullable type, [Required] or IsRequired()), or make the complex property required.");
            }

            ValidateOptionalComplexProperties(complex.ComplexTypeInternal, errors);
        }

        static bool HasRequiredMember(TypeBase complexType)
            => complexType.PropertyList.Any(p => !p.IsNullable)
               || complexType.ComplexPropertyList.Any(c => !c.IsNullable && HasRequiredMember(c.ComplexTypeInternal));
    }

    /// <summary>Configured table, schema and column names must not be empty (M-12): they would produce invalid SQL.</summary>
    private static void ValidateNames(EntityType entityType, List<string> errors)
    {
        if (entityType.ConfiguredTableName is { } table && string.IsNullOrWhiteSpace(table))
        {
            errors.Add($"The table or view name configured for '{entityType.DisplayName}' is empty. Pass a name to ToTable/ToView, or leave it out to use the default name.");
        }

        if (entityType.ConfiguredSchema is { } schema && string.IsNullOrWhiteSpace(schema))
        {
            errors.Add($"The schema configured for '{entityType.DisplayName}' is empty. Pass null to use the default schema.");
        }

        foreach (var property in entityType.ColumnPropertyList)
        {
            if (property.ConfiguredColumnName is { } column && string.IsNullOrWhiteSpace(column))
            {
                errors.Add($"The column name configured for '{property.DisplayName}' is empty. Pass a name to HasColumnName, or leave it out to use the default name.");
            }
        }
    }

    /// <summary>
    /// Length and precision facets the database would reject (M-12). A precision is accepted only where the store type takes
    /// one: <c>decimal</c> (precision and scale), the date and time types with fractional seconds (<c>datetime2(n)</c>,
    /// <c>datetimeoffset(n)</c>, <c>time(n)</c>; <c>timestamp(n)</c>, <c>timestamptz(n)</c>, <c>time(n)</c>, <c>interval(n)</c>)
    /// and the floating-point types (<c>float(n)</c>). Provider-specific limits (the largest decimal and fractional-seconds
    /// precision, the longest text) are checked by the provider.
    /// </summary>
    private static void ValidateFacets(Property property, List<string> errors)
    {
        if (property.MaxLength is { } maxLength && maxLength < 1)
        {
            errors.Add($"The maximum length of '{property.DisplayName}' is {maxLength}; it must be at least 1. Leave it unset for text or binary data of any length.");
        }

        var stored = StoredType(property);
        if (property.Precision is { } precision)
        {
            ValidatePrecision(property, stored, precision, errors);
        }

        if (property.Scale is { } scale)
        {
            if (stored != typeof(decimal))
            {
                errors.Add(
                    $"The scale of '{property.DisplayName}' is {scale}, but only decimal values take a scale and the property is of type '{DescribeType(property, stored)}'. "
                    + "Remove the scale (HasPrecision(precision) without a scale).");
            }
            else if (scale < 0 || (property.Precision is { } p && p >= 1 && scale > p))
            {
                errors.Add($"The scale of '{property.DisplayName}' is {scale}; it must be between 0 and the precision ({(property.Precision is { } q ? q.ToString(System.Globalization.CultureInfo.InvariantCulture) : "not set")}).");
            }
        }
    }

    private static void ValidatePrecision(Property property, Type stored, int precision, List<string> errors)
    {
        if (stored == typeof(decimal))
        {
            if (precision < 1)
            {
                errors.Add($"The precision of '{property.DisplayName}' is {precision}; it must be at least 1.");
            }
        }
        else if (IsFractionalSecondsType(stored))
        {
            if (precision < 0)
            {
                errors.Add($"The precision of '{property.DisplayName}' is {precision}; the fractional-seconds precision of a date or time type must be at least 0.");
            }
        }
        else if (stored == typeof(float) || stored == typeof(double))
        {
            // float(n) is a 4-byte real for n up to 24 and an 8-byte double precision from 25 to 53, on both databases;
            // a precision that selects the other size would hold values of the other CLR type.
            var (min, max) = stored == typeof(float) ? (1, 24) : (25, 53);
            if (precision < min || precision > max)
            {
                errors.Add(
                    $"The precision of '{property.DisplayName}' is {precision}; a '{(stored == typeof(float) ? "Single" : "Double")}' takes a precision from {min} to {max} "
                    + "(float(n) is a 4-byte real for n up to 24 and an 8-byte double precision from 25 to 53). Leave it unset for the default.");
            }
        }
        else
        {
            errors.Add(
                $"The property '{property.DisplayName}' of type '{DescribeType(property, stored)}' is configured with a precision ({precision}), but its store type takes none. "
                + "A precision applies to decimal, date and time (fractional seconds) and floating-point values: remove it"
                + (stored == typeof(string) || stored == typeof(byte[]) ? ", or use HasMaxLength to limit the length." : "."));
        }
    }

    /// <summary>The type of the values sent to the database: the converter's provider type, or the property's type (without <see cref="Nullable{T}"/>).</summary>
    private static Type StoredType(Property property)
    {
        var type = property.ValueConverter?.ProviderClrType ?? property.ClrType;
        return Nullable.GetUnderlyingType(type) ?? type;
    }

    private static string DescribeType(Property property, Type stored)
    {
        var declared = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        return declared == stored ? ModelFinalizer.TypeName(stored) : $"{ModelFinalizer.TypeName(declared)}' stored as '{ModelFinalizer.TypeName(stored)}";
    }

    /// <summary>The types mapped to store types with a fractional-seconds precision (<c>datetime2(n)</c>, <c>timestamp(n)</c>, <c>time(n)</c>, ...).</summary>
    private static bool IsFractionalSecondsType(Type type)
        => type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeOnly) || type == typeof(TimeSpan);
}
