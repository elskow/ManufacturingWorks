using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Audit
{
    private static string ChangeSummary(AuditRecord record)
    {
        if (record.Before is null && record.After is null)
        {
            return "—";
        }

        var changes = BuildFieldChanges(record.Before, record.After);

        if (changes.Count == 0)
        {
            return UiText.T("No field changes");
        }

        var statusChange = changes.FirstOrDefault(change => change.Name.Equals("status", StringComparison.OrdinalIgnoreCase))
            ?? changes.FirstOrDefault(change => change.Name.EndsWith("status", StringComparison.OrdinalIgnoreCase));

        if (statusChange is not null
            && statusChange.Before != "—"
            && statusChange.After != "—"
            && statusChange.Before != statusChange.After)
        {
            return $"{statusChange.Label}: {statusChange.Before} → {statusChange.After}";
        }

        if (record.Before is null)
        {
            return changes.Count == 1 ? UiText.T("1 field set") : UiText.T("{0} fields set", changes.Count);
        }

        if (record.After is null)
        {
            return changes.Count == 1 ? UiText.T("1 field cleared") : UiText.T("{0} fields cleared", changes.Count);
        }

        return changes.Count == 1 ? UiText.T("1 field changed") : UiText.T("{0} fields changed", changes.Count);
    }

    private static List<FieldChange> BuildFieldChanges(JsonElement? before, JsonElement? after)
    {
        if (before is null && after is null)
        {
            return [];
        }

        var beforeValue = before.GetValueOrDefault();
        var afterValue = after.GetValueOrDefault();
        var beforeIsObject = before is not null && beforeValue.ValueKind == JsonValueKind.Object;
        var afterIsObject = after is not null && afterValue.ValueKind == JsonValueKind.Object;

        if ((before is not null && !beforeIsObject) || (after is not null && !afterIsObject))
        {
            if (before is not null && after is not null && JsonValuesEqual(beforeValue, afterValue))
            {
                return [];
            }

            var beforeText = before is null ? "—" : FormatJsonValue(beforeValue);
            var afterText = after is null ? "—" : FormatJsonValue(afterValue);

            return
            [
                new FieldChange(
                    "payload",
                    UiText.T("Payload"),
                    beforeText,
                    afterText,
                    before is not null && IsStructured(beforeValue),
                    after is not null && IsStructured(afterValue))
            ];
        }

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (afterIsObject)
        {
            foreach (var property in afterValue.EnumerateObject())
            {
                if (seen.Add(property.Name))
                {
                    names.Add(property.Name);
                }
            }
        }

        if (beforeIsObject)
        {
            foreach (var property in beforeValue.EnumerateObject())
            {
                if (seen.Add(property.Name))
                {
                    names.Add(property.Name);
                }
            }
        }

        var changes = new List<FieldChange>();

        foreach (var name in names)
        {
            var hasBefore = false;
            var beforeProperty = default(JsonElement);

            if (beforeIsObject)
            {
                hasBefore = beforeValue.TryGetProperty(name, out beforeProperty);
            }

            var hasAfter = false;
            var afterProperty = default(JsonElement);

            if (afterIsObject)
            {
                hasAfter = afterValue.TryGetProperty(name, out afterProperty);
            }

            if (hasBefore && hasAfter && JsonValuesEqual(beforeProperty, afterProperty))
            {
                continue;
            }

            if (!hasBefore && !hasAfter)
            {
                continue;
            }

            changes.Add(new FieldChange(
                name,
                HumanizeField(name),
                hasBefore ? FormatFieldValue(name, beforeProperty) : "—",
                hasAfter ? FormatFieldValue(name, afterProperty) : "—",
                hasBefore && IsStructured(beforeProperty),
                hasAfter && IsStructured(afterProperty)));
        }

        return changes;
    }

    private static bool JsonValuesEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        return left.ValueKind switch
        {
            JsonValueKind.String => string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal),
            JsonValueKind.Object or JsonValueKind.Array => string.Equals(CompactJson(left), CompactJson(right), StringComparison.Ordinal),
            _ => true,
        };
    }

    private static bool IsStructured(JsonElement value) =>
        value.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

    private static string FormatFieldValue(string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String && name.EndsWith("status", StringComparison.OrdinalIgnoreCase))
        {
            var status = value.GetString();
            return string.IsNullOrWhiteSpace(status) ? "—" : Display.Label(status);
        }

        return FormatJsonValue(value);
    }

    private static string FormatJsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => string.IsNullOrEmpty(value.GetString()) ? "—" : value.GetString()!,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => UiText.T("Yes"),
        JsonValueKind.False => UiText.T("No"),
        JsonValueKind.Null or JsonValueKind.Undefined => "—",
        _ => CompactJson(value),
    };

    private static string CompactJson(JsonElement value) =>
        JsonSerializer.Serialize(value);

    private static string PrettyJson(JsonElement? value)
    {
        if (value is null)
        {
            return "—";
        }

        var node = JsonNode.Parse(value.Value.GetRawText());
        return node is null ? "—" : JsonSerializer.Serialize(node, PrettyJsonOptions);
    }

}
