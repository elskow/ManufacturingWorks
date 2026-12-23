using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing;

internal static class ManufacturingProblems
{
    internal static ApiProblem? Humanize(ApiProblem? problem)
    {
        if (problem is null)
        {
            return null;
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in problem.Fields)
        {
            fields[LabelFor(field.Key)] = Readable(field.Value);
        }

        return new ApiProblem(problem.Code, Detail(problem), problem.Status, fields);
    }

    private static string Detail(ApiProblem problem)
    {
        var detail = problem.Detail;

        if (string.IsNullOrWhiteSpace(detail))
        {
            return detail;
        }

        var containsPath = detail.Contains("materials.", StringComparison.Ordinal)
            || detail.Contains("operations.", StringComparison.Ordinal)
            || detail.Contains("lines.", StringComparison.Ordinal)
            || detail.Contains("outputs.", StringComparison.Ordinal)
            || detail.Contains("demand.", StringComparison.Ordinal)
            || detail.Contains("supply.", StringComparison.Ordinal);

        if (!containsPath)
        {
            return detail;
        }

        return problem.Code switch
        {
            "MANUFACTURING_RELEASE_VALIDATION_FAILED" => "Some release checks did not pass. Review the items below.",
            "MANUFACTURING_ORDER_INCOMPLETE" => "The order still has unfinished items.",
            "MANUFACTURING_OPERATION_SEQUENCE_INVALID" => "Finish the earlier operations before reporting this one.",
            "MANUFACTURING_OPERATIONS_INCOMPLETE" => "Every routing operation must be completed before the order can complete.",
            "MANUFACTURING_DEFINITION_IN_USE" => "This definition is still used by released or in-progress production orders.",
            "MANUFACTURING_WORK_CENTER_IN_USE" => "This work center is still used by production or routing operations.",
            "MANUFACTURING_RESCHEDULE_NOT_ALLOWED" => "This order cannot be rescheduled after operations or reports have recorded movement.",
            "MANUFACTURING_RESCHEDULE_DATE_INVALID" => "Check the planned start and finish dates.",
            "MANUFACTURING_ALLOCATION_INVALID" => "Output cost allocations must each be above zero and total 100%.",
            "MANUFACTURING_OUTPUT_LINE_DUPLICATE" => "An output item appears more than once. Report each output item once.",
            "MANUFACTURING_OUTPUT_CONFLICT" => "Two output lines conflict on the same lot or serial.",
            "MANUFACTURING_REPORT_DATE_OUT_OF_BOUNDS" => "The report date is outside the planned order dates. Supply a date exception reason.",
            "MANUFACTURING_OPERATION_OVERRIDE_REASON_REQUIRED" => "Overriding operation sequence or quantity requires a reason.",
            "MANUFACTURING_CONSUMPTION_EXCEEDS_ISSUED" => "Consumption cannot exceed the quantity issued to the order.",
            "MANUFACTURING_QUALITY_HOLD_OPEN" => "The order is blocked by an open quality hold or inspection.",
            "MANUFACTURING_OPEN_NONCONFORMANCE" => "The order or lot has an open nonconformance.",
            _ => "Check the listed items.",
        };
    }

    private static string Readable(string value)
    {
        var trimmed = value.Trim();

        if (trimmed.Length == 0)
        {
            return "Check this value.";
        }

        if (trimmed.Equals("Required.", StringComparison.OrdinalIgnoreCase))
        {
            return "This field is required.";
        }

        if (trimmed.Equals("Duplicate.", StringComparison.OrdinalIgnoreCase))
        {
            return "This value appears twice.";
        }

        if (trimmed.Equals("Not negative.", StringComparison.OrdinalIgnoreCase))
        {
            return "Must not be negative.";
        }

        return trimmed.Any(char.IsWhiteSpace) ? trimmed : $"Check this value ({trimmed}).";
    }

    private static string LabelFor(string key)
    {
        if (key.StartsWith("operations.", StringComparison.Ordinal))
        {
            return IndexedLabel("Operation", key["operations.".Length..], sequence: true);
        }

        if (key.StartsWith("definitionRevisionIds.", StringComparison.Ordinal))
        {
            return key["definitionRevisionIds.".Length..] switch
            {
                "formulaRevisionId" => "Formula revision",
                "bomRevisionId" => "BOM revision",
                "routingRevisionId" => "Routing revision",
                _ => "Definition revisions",
            };
        }

        if (key.StartsWith("lines.", StringComparison.Ordinal))
        {
            var rest = key["lines.".Length..];

            if (rest.Equals("total", StringComparison.Ordinal))
            {
                return "Total planned yield";
            }

            if (rest.Equals("allocationPercentage", StringComparison.Ordinal))
            {
                return "Total cost allocation";
            }

            return IndexedLabel("Line", rest, sequence: false);
        }

        if (key.StartsWith("materials.", StringComparison.Ordinal))
        {
            return IndexedLabel("Material line", key["materials.".Length..], sequence: false);
        }

        if (key.StartsWith("demand.", StringComparison.Ordinal))
        {
            return IndexedLabel("Demand line", key["demand.".Length..], sequence: false);
        }

        if (key.StartsWith("supply.", StringComparison.Ordinal))
        {
            return IndexedLabel("Supply line", key["supply.".Length..], sequence: false);
        }

        if (key.StartsWith("outputs.", StringComparison.Ordinal))
        {
            return IndexedLabel("Output line", key["outputs.".Length..], sequence: false);
        }

        if (key.StartsWith("scrap.", StringComparison.Ordinal))
        {
            return IndexedLabel("Scrap line", key["scrap.".Length..], sequence: false);
        }

        if (key.StartsWith("loss.", StringComparison.Ordinal))
        {
            return IndexedLabel("Loss line", key["loss.".Length..], sequence: false);
        }

        if (key.Equals("output", StringComparison.Ordinal))
        {
            return "Output";
        }

        if (key.StartsWith("output.", StringComparison.Ordinal))
        {
            return $"Output {FieldLabel(key["output.".Length..])}";
        }

        if (key.Equals("lines", StringComparison.Ordinal))
        {
            return "Revision lines";
        }

        if (key.Equals("facility", StringComparison.Ordinal))
        {
            return "Facility";
        }

        if (key.Equals("dates", StringComparison.Ordinal))
        {
            return "Planned dates";
        }

        return FieldLabel(key);
    }

    private static string IndexedLabel(string prefix, string rest, bool sequence)
    {
        var parts = rest.Split('.', 2, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            return prefix;
        }

        var position = int.TryParse(parts[0], out var number)
            ? sequence ? number.ToString() : (number + 1).ToString()
            : parts[0];

        var head = $"{prefix} {position}";

        return parts.Length == 1 || parts[1].Length == 0
            ? head
            : $"{head} · {FieldLabel(parts[1])}";
    }

    private static string FieldLabel(string field) => field switch
    {
        "itemId" => "Item",
        "item" => "Item",
        "quantity" => "Quantity",
        "uom" => "Unit",
        "scrapFactor" => "Scrap factor",
        "issuePolicy" => "Issue policy",
        "lineType" => "Line type",
        "plannedYieldPercentage" => "Planned yield %",
        "outputType" => "Output type",
        "allocationPercentage" => "Cost allocation %",
        "sequence" => "Sequence",
        "workCenterId" => "Work center",
        "setupMinutes" => "Setup minutes",
        "runTimeMinutesPerUnit" => "Minutes per unit",
        "instructions" => "Instructions",
        "settings" => "Company settings",
        "stockManaged" => "Stock managed",
        "reasonCode" => "Reason code",
        "note" => "Note",
        "startedQuantity" => "Started quantity",
        "completedQuantity" => "Completed quantity",
        "rejectedQuantity" => "Rejected quantity",
        "operationSequence" => "Operation",
        "reason" => "Reason",
        "status" => "Status",
        "revisionId" => "Revision",
        "revisionCode" => "Revision code",
        "effectiveFrom" => "Effective from",
        "effectiveTo" => "Effective to",
        "plannedStart" => "Planned start",
        "plannedFinish" => "Planned finish",
        "plannedQuantity" => "Planned quantity",
        "definitionRevisionId" => "Definition revision",
        "facilityId" => "Facility",
        "legalEntityId" => "Legal entity",
        "departmentId" => "Department",
        "requiredDate" => "Required date",
        "needDate" => "Need date",
        "dueDate" => "Due date",
        "runKey" => "Run key",
        "horizonStart" => "Horizon start",
        "horizonEnd" => "Horizon end",
        "parentLotId" => "Parent output lot",
        "outputLotId" => "New output lot",
        "reworkQuantity" => "Rework quantity",
        "warehouseId" => "Warehouse",
        "storageLocationId" => "Storage location",
        "lotId" => "Lot",
        "lotCode" => "Lot code",
        "serialCode" => "Serial code",
        "overrideReason" => "Override reason",
        "reportedAt" => "Report date",
        "reportedAtReason" => "Date exception reason",
        "progressOverrideReason" => "Progress override reason",
        "qualityHeld" => "Quality held quantity",
        "blocked" => "Blocked quantity",
        "inspectionIds" => "Inspections",
        "nonconformanceIds" => "Nonconformances",
        "version" => "Version",
        "Idempotency-Key" => "Idempotency key",
        "materialLineId" => "Material line",
        "plannedOutputPercentage" => "Planned output %",
        "parentLotIds" => "Parent lots",
        "serialId" => "Serial",
        "date" => "Date",
        "facility" => "Facility",
        "dates" => "Planned dates",
        "definition" => "Definition",
        "revision" => "Revision",
        "model" => "Production model",
        "legalEntity" => "Legal entity",
        "authorization" => "Authorization",
        _ => SplitWords(field),
    };

    private static string SplitWords(string field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return "Field";
        }

        var spaced = string.Concat(field.Select((character, index) =>
            index > 0 && char.IsUpper(character) && !char.IsUpper(field[index - 1])
                ? $" {character}"
                : character.ToString()));

        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }
}
