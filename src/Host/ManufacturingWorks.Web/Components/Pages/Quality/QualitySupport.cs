using System.Globalization;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality;

internal static class QualitySupport
{
    public static ApiProblem Missing(string field, string detail) =>
        new("WEB_VALIDATION_FAILED", detail, 0, new Dictionary<string, string> { [field] = detail });

    public static string ShortId(Guid? id) =>
        id is null ? "—" : id.Value.ToString()[..8];

    public static string Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    public static string Timestamp(DateTimeOffset? value, string? timeZone) =>
        value is null ? "—" : Display.TimestampInZone(value, timeZone);

    public static string SourceReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "—";
        }

        return Guid.TryParse(value, out _) ? $"{value[..8]}…" : value;
    }

    public static string LotLabel(IReadOnlyList<LotView> lots, Guid? lotId) =>
        lotId is null
            ? UiText.T("Not recorded")
            : lots.FirstOrDefault(x => x.Id == lotId)?.Code ?? ShortId(lotId);

    public static string ItemLabel(IReadOnlyList<Item> items, Guid itemId)
    {
        var item = items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    public static string InspectionNumber(IReadOnlyList<Inspection> inspections, Guid? inspectionId) =>
        inspectionId is null
            ? UiText.T("Not linked")
            : inspections.FirstOrDefault(x => x.Id == inspectionId.Value)?.InspectionNumber ?? ShortId(inspectionId);

    public static bool TryPositive(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value > 0;

    public static bool TryDate(string raw, out DateOnly value) =>
        DateOnly.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out value);

    public static string Today(int days = 0) => Today(null, days);

    public static string Today(string? timeZone, int days = 0)
    {
        var moment = DateTimeOffset.UtcNow.AddDays(days);

        if (!string.IsNullOrWhiteSpace(timeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
        {
            return TimeZoneInfo.ConvertTime(moment, zone)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return moment.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static bool TryCharacteristics(
        IReadOnlyList<CharacteristicDraft> drafts,
        out List<object> characteristics,
        out string detail)
    {
        characteristics = [];

        foreach (var draft in drafts)
        {
            if (string.IsNullOrWhiteSpace(draft.Code))
            {
                detail = UiText.T("Every characteristic needs a code.");
                return false;
            }

            if (draft.CharacteristicType is not ("numeric" or "attribute" or "visual"))
            {
                detail = UiText.T("A characteristic type must be numeric, attribute, or visual.");
                return false;
            }

            if (draft.IsObservationOnly)
            {
                if (draft.Uom.Trim().Length > 16)
                {
                    detail = UiText.T("A unit of measure may not exceed 16 characters.");
                    return false;
                }

                characteristics.Add(new
                {
                    code = draft.Code.Trim(),
                    uom = draft.Uom.Trim(),
                    characteristicType = draft.CharacteristicType,
                    lowerLimit = (string?)null,
                    upperLimit = (string?)null,
                    precision = 0,
                });
                continue;
            }

            if (string.IsNullOrWhiteSpace(draft.Uom))
            {
                detail = UiText.T("Every numeric characteristic needs a code and a unit.");
                return false;
            }

            if (!decimal.TryParse(draft.LowerLimit.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var lower)
                || !decimal.TryParse(draft.UpperLimit.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var upper))
            {
                detail = UiText.T("Every numeric characteristic needs numeric lower and upper limits.");
                return false;
            }

            if (lower > upper)
            {
                detail = UiText.T("A lower limit may not exceed its upper limit.");
                return false;
            }

            if (draft.Precision is < 0 or > 6)
            {
                detail = UiText.T("Precision must be between 0 and 6.");
                return false;
            }

            characteristics.Add(new
            {
                code = draft.Code.Trim(),
                uom = draft.Uom.Trim(),
                characteristicType = "numeric",
                lowerLimit = draft.LowerLimit.Trim(),
                upperLimit = draft.UpperLimit.Trim(),
                precision = draft.Precision,
            });
        }

        if (characteristics.Count == 0)
        {
            detail = UiText.T("An inspection plan requires at least one characteristic.");
            return false;
        }

        detail = "";
        return true;
    }
}

public sealed record InspectionReleaseRequest(Inspection Inspection, string? Quantity);

internal sealed class CharacteristicDraft
{
    public string Code { get; set; } = "";
    public string Uom { get; set; } = "";
    public string CharacteristicType { get; set; } = "numeric";
    public string LowerLimit { get; set; } = "0";
    public string UpperLimit { get; set; } = "0";
    public int Precision { get; set; } = 2;

    public bool IsObservationOnly => CharacteristicType != "numeric";
}
