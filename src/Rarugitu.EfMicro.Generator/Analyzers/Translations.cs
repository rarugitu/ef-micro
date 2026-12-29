using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>
    /// The members that may have a SQL translation, so that EFM1012 can tell the ones that surely have none (QRY-8). They are
    /// the members the query translator and the providers' translators handle (docs/providers.md). A member that one provider
    /// translates counts as translated, and so does one whose translation depends on the model: the run-time check rejects
    /// it where it has none. A test compares this list with what both providers do.
    /// </summary>
    internal static class Translations
    {
        /// <param name="method">The method called.</param>
        /// <param name="receiver">The type of the value it is called on, or <see langword="null"/> for a static method.</param>
        public static bool MayTranslate(IMethodSymbol method, ITypeSymbol? receiver)
        {
            var type = method.ContainingType;
            if (method.MethodKind == MethodKind.DelegateInvoke || type is null)
            {
                return false;
            }

            if (SymbolHelpers.IsEfMicroAssembly(type.ContainingAssembly))
            {
                return true;
            }

            var count = method.Parameters.Length;
            switch (method.Name)
            {
                // Equality is translated for every type of a column; text only for the types the database knows, except that a
                // DateTime (not a DateTime?) has none.
                case "Equals" when count <= 2 && method.ReturnType.SpecialType == SpecialType.System_Boolean:
                    return !method.Parameters.Any(p => p.Type.Name == "StringComparison");
                case "ToString" when count == 0:
                    return receiver is null or ITypeParameterSymbol
                           || (receiver.SpecialType != SpecialType.System_DateTime
                               && (IsScalar(receiver) || IsByteArray(receiver) || (SymbolHelpers.IsInSystemNamespace(receiver) && !IsSequence(receiver))));
                case "Contains" when count == 1 && !method.IsStatic && type.SpecialType != SpecialType.System_String:
                    return IsSequence(type);
                case "ToArray" when count == 0:
                    // List<T>.ToArray() copies a loaded collection.
                    return IsSequence(type);
                case "Create" when type.Name is "Tuple" or "ValueTuple" or "KeyValuePair" && SymbolHelpers.IsInSystemNamespace(type):
                    // A tuple only gives the values their shape, as an anonymous type does.
                    return true;
            }

            if (type.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            {
                return false;
            }

            return type.Name switch
            {
                "String" => IsStringMethod(method),
                "Math" or "MathF" => IsMathFunction(method),
                "Decimal" => method.IsStatic && IsMathFunction(method),
                "DateTime" or "DateTimeOffset" or "DateOnly" => !method.IsStatic && count == 1
                    && method.Name is "AddYears" or "AddMonths" or "AddDays" or "AddHours" or "AddMinutes" or "AddSeconds" or "AddMilliseconds",
                "TimeOnly" => count == 1 && method.Name is "AddHours" or "AddMinutes",
                "Convert" => count == 1 && (method.Parameters[0].Type.SpecialType != SpecialType.System_Char || method.Name == "ToString")
                    && method.Name is "ToInt32" or "ToInt64" or "ToInt16" or "ToByte" or "ToDecimal" or "ToDouble" or "ToBoolean" or "ToString",
                "Guid" => method.Name == "NewGuid",
                "Enum" => method.Name == "HasFlag",
                "Nullable" => method.Name == "GetValueOrDefault",
                "MemoryExtensions" => method.Name == "Contains",
                _ => false,
            };
        }

        /// <param name="property">The property read.</param>
        /// <param name="receiver">The type of the value it is read from.</param>
        public static bool MayTranslate(IPropertySymbol property, ITypeSymbol receiver)
        {
            if (property.IsIndexer)
            {
                return property.ContainingType.SpecialType == SpecialType.System_String;
            }

            if (IsByteArray(receiver))
            {
                return false;
            }

            if (property.ContainingType.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            {
                return true;
            }

            return property.ContainingType.Name switch
            {
                "DateTime" => IsDatePart(property.Name) || IsTimePart(property.Name) || property.Name == "Date",
                "DateTimeOffset" => IsDatePart(property.Name) || IsTimePart(property.Name) || property.Name is "Date" or "UtcDateTime",
                "DateOnly" => IsDatePart(property.Name),
                "TimeOnly" => IsTimePart(property.Name),
                "TimeSpan" => property.Name is "TotalDays" or "TotalHours" or "TotalMinutes" or "TotalSeconds" or "TotalMilliseconds",
                "String" => property.Name == "Length",
                "Nullable" => true,

                // Tuples, KeyValuePair and other types a projection creates or a converter stores.
                _ => !IsScalar(property.ContainingType),
            };
        }

        public static bool MayTranslate(IBinaryOperation operation)
            => operation.OperatorKind switch
            {
                BinaryOperatorKind.LeftShift or BinaryOperatorKind.RightShift => false,
                BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide => !IsSystemType(operation.LeftOperand.Type, "TimeSpan") && !IsSystemType(operation.RightOperand.Type, "TimeSpan"),
                BinaryOperatorKind.Subtract => !IsSystemType(operation.LeftOperand.Type, "TimeOnly"),
                _ => true,
            };

        /// <summary>Whether a value of <paramref name="type"/> is one SQL value, as far as the type alone tells.</summary>
        public static bool IsScalar(ITypeSymbol? type)
        {
            if (type is null)
            {
                return false;
            }

            type = SymbolHelpers.Unwrap(type);
            return type.TypeKind == TypeKind.Enum
                   || type.SpecialType is (>= SpecialType.System_Boolean and <= SpecialType.System_String) or SpecialType.System_DateTime
                   || IsSystemType(type, "DateTimeOffset") || IsSystemType(type, "DateOnly") || IsSystemType(type, "TimeOnly") || IsSystemType(type, "TimeSpan")
                   || IsSystemType(type, "Guid");
        }

        /// <summary>A <c>byte[]</c> is one SQL value, not a collection.</summary>
        public static bool IsByteArray(ITypeSymbol? type) => type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte };

        public static bool IsSequence(ITypeSymbol? type)
            => type is not null && type.SpecialType != SpecialType.System_String
               && (type is IArrayTypeSymbol
                   || type.SpecialType == SpecialType.System_Collections_IEnumerable
                   || type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable));

        private static bool IsStringMethod(IMethodSymbol method)
        {
            var parameters = method.Parameters;
            return (method.Name, parameters.Length) switch
            {
                ("ToUpper" or "ToLower" or "ToUpperInvariant" or "ToLowerInvariant", 0) => true,
                ("Trim" or "TrimStart" or "TrimEnd", 0 or 1) => true,
                ("Contains" or "StartsWith" or "EndsWith" or "IndexOf", 1) => true,
                ("CompareTo", 1) => parameters[0].Type.SpecialType == SpecialType.System_String,
                ("Substring", 1 or 2) => true,
                ("Replace", 2) => true,
                ("Compare", 2) => true,
                ("IsNullOrEmpty" or "IsNullOrWhiteSpace", 1) => true,
                _ => false,
            };
        }

        private static bool IsMathFunction(IMethodSymbol method)
            => (method.Name, method.Parameters.Length) switch
            {
                ("Abs" or "Floor" or "Ceiling" or "Round" or "Truncate" or "Sqrt" or "Sign", 1) => true,
                ("Round", 2) => method.Parameters[1].Type.SpecialType == SpecialType.System_Int32,
                ("Max" or "Min" or "Pow", 2) => true,
                _ => false,
            };

        private static bool IsDatePart(string name) => name is "Year" or "Month" or "Day" or "DayOfYear" or "DayOfWeek";

        private static bool IsTimePart(string name) => name is "Hour" or "Minute" or "Second" or "Millisecond" or "Microsecond" or "Nanosecond";

        private static bool IsSystemType(ITypeSymbol? type, string name)
            => type is not null && SymbolHelpers.Unwrap(type) is { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } system && system.Name == name;

        /// <summary>
        /// Whether no model can map <paramref name="property"/>, read from a value of type <paramref name="receiver"/>: it has
        /// <c>[NotMapped]</c>, or it is computed (no setter, no field to set and no constructor parameter of its name, M-3).
        /// </summary>
        public static bool IsUnmapped(IPropertySymbol property, ITypeSymbol receiver)
        {
            var type = property.ContainingType;
            if (property.IsStatic || property.IsIndexer || property.IsAbstract || type.TypeKind is not (TypeKind.Class or TypeKind.Struct)
                || type.IsAnonymousType || type.IsTupleType || SymbolHelpers.Unwrap(receiver) is not INamedTypeSymbol owner)
            {
                return false;
            }

            if (SymbolHelpers.IsNotMapped(property))
            {
                return true;
            }

            // The private fields of a type from another assembly are not visible here.
            return type.Locations.Any(l => l.IsInSource)
                   && SymbolHelpers.FindSetter(property) is null
                   && !HasField(type, owner, property)
                   && !owner.InstanceConstructors.Concat(type.InstanceConstructors)
                       .Any(c => c.Parameters.Any(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase)));
        }

        private static bool HasField(INamedTypeSymbol type, INamedTypeSymbol owner, IPropertySymbol property)
        {
            if (type.GetMembers().Any(m => m is IFieldSymbol field && SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property)))
            {
                return true;
            }

            var camel = char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
            for (INamedTypeSymbol? current = owner; current is not null; current = current.BaseType)
            {
                foreach (var name in new[] { "_" + camel, "_" + property.Name, "m_" + camel })
                {
                    if (current.GetMembers(name).Any(m => m is IFieldSymbol))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
