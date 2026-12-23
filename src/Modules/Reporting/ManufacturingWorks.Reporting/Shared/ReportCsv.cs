using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Reporting;

internal static class ReportCsv
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static string Build(string reportKey, object report)
    {
        var metadata = new List<IReadOnlyList<string?>>
        {
            new[] { "Report", reportKey },
        };
        var properties = report.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var envelope = properties.FirstOrDefault(property => property.Name == "Envelope")?.GetValue(report);

        if (envelope is not null)
        {
            AddMetadata(metadata, envelope, "", 1);
        }

        foreach (var property in properties)
        {
            if (property.Name == "Envelope")
            {
                continue;
            }

            var value = property.GetValue(report);

            if (value is null || IsEnumerable(value))
            {
                continue;
            }

            AddMetadata(metadata, value, ToCamel(property.Name), 0);
        }

        var builder = new System.Text.StringBuilder();
        builder.Append(CsvFormat.Build(["Field", "Value"], metadata));

        var (headers, rows) = PrimaryTable(properties, report);

        if (headers.Count > 0)
        {
            builder.Append('\n');
            builder.Append(CsvFormat.Build(headers, rows).TrimStart('\uFEFF'));
        }

        return builder.ToString();
    }

    private static void AddMetadata(
        List<IReadOnlyList<string?>> metadata,
        object value,
        string prefix,
        int depth)
    {
        if (depth > 2)
        {
            metadata.Add(new[] { prefix, FormatScalar(value) });
            return;
        }

        var properties = value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0)
            .ToList();

        if (properties.Count == 0)
        {
            metadata.Add(new[] { prefix, FormatScalar(value) });
            return;
        }

        foreach (var property in properties)
        {
            var propertyValue = property.GetValue(value);
            var name = string.IsNullOrEmpty(prefix)
                ? ToCamel(property.Name)
                : $"{prefix}.{ToCamel(property.Name)}";

            if (propertyValue is null)
            {
                metadata.Add(new[] { name, "" });
                continue;
            }

            if (propertyValue is string or Guid or DateOnly or DateTimeOffset or decimal or int or long
                or bool or double or float or short or byte || propertyValue.GetType().IsEnum)
            {
                metadata.Add(new[] { name, FormatScalar(propertyValue) });
                continue;
            }

            if (propertyValue is IEnumerable enumerable and not string)
            {
                var items = enumerable.Cast<object?>().ToList();
                metadata.Add(new[] { name, string.Join("; ", items.Select(FormatScalar)) });
                continue;
            }

            if (depth + 1 <= 2)
            {
                AddMetadata(metadata, propertyValue, name, depth + 1);
            }
            else
            {
                metadata.Add(new[] { name, FormatScalar(propertyValue) });
            }
        }
    }

    private static (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows) PrimaryTable(
        PropertyInfo[] properties,
        object report)
    {
        var candidates = properties
            .Where(property => property.Name != "Envelope")
            .Select(property => (property, value: property.GetValue(report)))
            .Where(candidate => candidate.value is IEnumerable and not string)
            .ToList();

        var parents = candidates.FirstOrDefault(candidate => candidate.property.Name == "Parents");
        var children = candidates.FirstOrDefault(candidate => candidate.property.Name == "Children");

        if (parents.property is not null && children.property is not null)
        {
            var genealogyRows = new List<IReadOnlyList<string?>>();

            foreach (var (relation, candidate) in new[] { ("parent", parents), ("child", children) })
            {
                var links = ToItems(candidate.value);

                foreach (var link in links)
                {
                    var flattened = Flatten(link, 0);
                    var row = new List<string?> { relation, candidate.property.Name };

                    foreach (var key in new[] { "Depth", "LotId", "LotCode", "ItemId", "ItemCode", "Quantity", "SourceModule", "SourceType", "ProductionOrderId", "CreatedAt" })
                    {
                        row.Add(flattened.TryGetValue(key, out var value) ? value : "");
                    }

                    genealogyRows.Add(row);
                }
            }

            return (
                ["Relation", "Collection", "Depth", "LotId", "LotCode", "ItemId", "ItemCode", "Quantity", "SourceModule", "SourceType", "ProductionOrderId", "CreatedAt"],
                genealogyRows);
        }

        PropertyInfo? primaryProperty = null;
        object? primaryValue = null;

        foreach (var candidate in candidates)
        {
            if (candidate.property.Name is "Rows" or "Lines")
            {
                primaryProperty = candidate.property;
                primaryValue = candidate.value;
                break;
            }
        }

        if (primaryProperty is null && candidates.Count > 0)
        {
            primaryProperty = candidates[0].property;
            primaryValue = candidates[0].value;
        }

        if (primaryProperty is null)
        {
            return ([], []);
        }

        var elementType = CollectionElementType(primaryProperty.PropertyType);
        var primaryItems = ToItems(primaryValue);
        var headers = elementType is null
            ? new List<string>()
            : FlattenHeaders(elementType);
        var tableRows = primaryItems
            .Select(item => (IReadOnlyList<string?>)headers
                .Select(header => Flatten(item, 0).TryGetValue(header, out var value) ? value : "")
                .ToList())
            .ToList();

        if (headers.Count == 0 && tableRows.Count > 0)
        {
            headers = tableRows[0].Select(value => value ?? "").ToList();
        }

        return (headers, tableRows);
    }

    private static List<object?> ToItems(object? value)
    {
        if (value is not IEnumerable enumerable)
        {
            return [];
        }

        if (value is string)
        {
            return [];
        }

        return enumerable.Cast<object?>().Where(item => item is not null).ToList();
    }

    private static Type? CollectionElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        var enumerable = type.GetInterfaces()
            .Append(type)
            .FirstOrDefault(candidate => candidate.IsGenericType
                && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        return enumerable?.GetGenericArguments()[0];
    }

    private static List<string> FlattenHeaders(Type type)
    {
        var headers = new List<string>();

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(property => property.GetIndexParameters().Length == 0))
        {
            if (IsScalar(property.PropertyType))
            {
                headers.Add(ToCamel(property.Name));
                continue;
            }

            if (property.PropertyType.IsGenericType
                && property.PropertyType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                headers.Add(ToCamel(property.Name));
                continue;
            }

            if (property.PropertyType.IsClass && property.PropertyType != typeof(string))
            {
                foreach (var nested in property.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                             .Where(nestedProperty => nestedProperty.GetIndexParameters().Length == 0
                                 && IsScalar(nestedProperty.PropertyType)))
                {
                    headers.Add($"{ToCamel(property.Name)}.{ToCamel(nested.Name)}");
                }

                continue;
            }

            headers.Add(ToCamel(property.Name));
        }

        return headers;
    }

    private static Dictionary<string, string?> Flatten(object? value, int depth, string prefix = "")
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);

        if (value is null || depth > 2)
        {
            if (!string.IsNullOrEmpty(prefix))
            {
                result[prefix] = FormatScalar(value);
            }

            return result;
        }

        var type = value.GetType();

        if (IsScalar(type))
        {
            result[prefix] = FormatScalar(value);
            return result;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(property => property.GetIndexParameters().Length == 0))
        {
            var propertyValue = property.GetValue(value);
            var name = string.IsNullOrEmpty(prefix)
                ? ToCamel(property.Name)
                : $"{prefix}.{ToCamel(property.Name)}";

            if (propertyValue is null)
            {
                result[name] = "";
                continue;
            }

            if (IsScalar(propertyValue.GetType()))
            {
                result[name] = FormatScalar(propertyValue);
                continue;
            }

            if (propertyValue is IEnumerable and not string)
            {
                result[name] = JsonSerializer.Serialize(propertyValue, JsonOptions);
                continue;
            }

            if (depth < 2)
            {
                foreach (var nested in Flatten(propertyValue, depth + 1, name))
                {
                    result[nested.Key] = nested.Value;
                }
            }
            else
            {
                result[name] = JsonSerializer.Serialize(propertyValue, JsonOptions);
            }
        }

        return result;
    }

    private static bool IsScalar(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsPrimitive
            || underlying.IsEnum
            || underlying == typeof(string)
            || underlying == typeof(decimal)
            || underlying == typeof(Guid)
            || underlying == typeof(DateOnly)
            || underlying == typeof(DateTimeOffset);
    }

    private static string FormatScalar(object? value) =>
        value switch
        {
            null => "",
            string text => text,
            bool flag => flag ? "true" : "false",
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };

    private static bool IsEnumerable(object value) => value is IEnumerable and not string;

    private static string ToCamel(string name) =>
        name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
