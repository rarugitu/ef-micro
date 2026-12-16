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
        }

        provider.ValidateModel(model, errors);
    }
}
