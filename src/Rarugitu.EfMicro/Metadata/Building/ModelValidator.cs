using Rarugitu.EfMicro.Providers;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>Cross-cutting model checks with actionable messages (MAP-11). Provider-specific checks run last.</summary>
internal static class ModelValidator
{
    public static void Validate(Model model, DatabaseProvider provider, List<string> errors)
    {
        foreach (var entityType in model.EntityTypeList)
        {
            var columns = new Dictionary<string, Property>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in entityType.ColumnPropertyList)
            {
                if (property.ColumnName.Length > 0 && !columns.TryAdd(property.ColumnName, property))
                {
                    errors.Add($"The properties '{columns[property.ColumnName].DisplayName}' and '{property.DisplayName}' are both mapped to column '{property.ColumnName}' of '{entityType.TableName}'.");
                }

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
}
