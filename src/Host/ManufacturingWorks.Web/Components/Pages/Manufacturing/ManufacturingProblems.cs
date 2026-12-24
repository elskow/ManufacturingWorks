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
            "MANUFACTURING_RELEASE_VALIDATION_FAILED" => UiText.T("Some release checks did not pass. Review the items below."),
            "MANUFACTURING_ORDER_INCOMPLETE" => UiText.T("The order still has unfinished items."),
            "MANUFACTURING_OPERATION_SEQUENCE_INVALID" => UiText.T("Finish the earlier operations before reporting this one."),
            "MANUFACTURING_OPERATIONS_INCOMPLETE" => UiText.T("Every routing operation must be completed before the order can complete."),
            "MANUFACTURING_DEFINITION_IN_USE" => UiText.T("This definition is still used by released or in-progress production orders."),
            "MANUFACTURING_WORK_CENTER_IN_USE" => UiText.T("This work center is still used by production or routing operations."),
            "MANUFACTURING_RESCHEDULE_NOT_ALLOWED" => UiText.T("This order cannot be rescheduled after operations or reports have recorded movement."),
            "MANUFACTURING_RESCHEDULE_DATE_INVALID" => UiText.T("Check the planned start and finish dates."),
            "MANUFACTURING_ALLOCATION_INVALID" => UiText.T("Output cost allocations must each be above zero and total 100%."),
            "MANUFACTURING_OUTPUT_LINE_DUPLICATE" => UiText.T("An output item appears more than once. Report each output item once."),
            "MANUFACTURING_OUTPUT_CONFLICT" => UiText.T("Two output lines conflict on the same lot or serial."),
            "MANUFACTURING_REPORT_DATE_OUT_OF_BOUNDS" => UiText.T("The report date is outside the planned order dates. Supply a date exception reason."),
            "MANUFACTURING_OPERATION_OVERRIDE_REASON_REQUIRED" => UiText.T("Overriding operation sequence or quantity requires a reason."),
            "MANUFACTURING_CONSUMPTION_EXCEEDS_ISSUED" => UiText.T("Consumption cannot exceed the quantity issued to the order."),
            "MANUFACTURING_QUALITY_HOLD_OPEN" => UiText.T("The order is blocked by an open quality hold or inspection."),
            "MANUFACTURING_OPEN_NONCONFORMANCE" => UiText.T("The order or lot has an open nonconformance."),
            _ => UiText.T("Check the listed items."),
        };
    }

    private static string Readable(string value)
    {
        var trimmed = value.Trim();

        if (trimmed.Length == 0)
        {
            return UiText.T("Check this value.");
        }

        if (trimmed.Equals("Required.", StringComparison.OrdinalIgnoreCase))
        {
            return UiText.T("This field is required.");
        }

        if (trimmed.Equals("Duplicate.", StringComparison.OrdinalIgnoreCase))
        {
            return UiText.T("This value appears twice.");
        }

        if (trimmed.Equals("Not negative.", StringComparison.OrdinalIgnoreCase))
        {
            return UiText.T("Must not be negative.");
        }

        return trimmed.Any(char.IsWhiteSpace) ? trimmed : UiText.T("Check this value ({0}).", trimmed);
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
                "formulaRevisionId" => UiText.T("Formula revision"),
                "bomRevisionId" => UiText.T("BOM revision"),
                "routingRevisionId" => UiText.T("Routing revision"),
                _ => UiText.T("Definition revisions"),
            };
        }

        if (key.StartsWith("lines.", StringComparison.Ordinal))
        {
            var rest = key["lines.".Length..];

            if (rest.Equals("total", StringComparison.Ordinal))
            {
                return UiText.T("Total planned yield");
            }

            if (rest.Equals("allocationPercentage", StringComparison.Ordinal))
            {
                return UiText.T("Total cost allocation");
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
            return UiText.T("Output");
        }

        if (key.StartsWith("output.", StringComparison.Ordinal))
        {
            return UiText.T("Output {0}", FieldLabel(key["output.".Length..]));
        }

        if (key.Equals("lines", StringComparison.Ordinal))
        {
            return UiText.T("Revision lines");
        }

        if (key.Equals("facility", StringComparison.Ordinal))
        {
            return UiText.T("Facility");
        }

        if (key.Equals("dates", StringComparison.Ordinal))
        {
            return UiText.T("Planned dates");
        }

        return FieldLabel(key);
    }

    private static string IndexedLabel(string prefix, string rest, bool sequence)
    {
        var parts = rest.Split('.', 2, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            return UiText.T(prefix);
        }

        var position = int.TryParse(parts[0], out var number)
            ? sequence ? number.ToString() : (number + 1).ToString()
            : parts[0];

        var head = UiText.T("{0} {1}", UiText.T(prefix), position);

        return parts.Length == 1 || parts[1].Length == 0
            ? head
            : $"{head} · {FieldLabel(parts[1])}";
    }

    private static string FieldLabel(string field) => field switch
    {
        "itemId" => UiText.T("Item"),
        "item" => UiText.T("Item"),
        "quantity" => UiText.T("Quantity"),
        "uom" => UiText.T("Unit"),
        "scrapFactor" => UiText.T("Scrap factor"),
        "issuePolicy" => UiText.T("Issue policy"),
        "lineType" => UiText.T("Line type"),
        "plannedYieldPercentage" => UiText.T("Planned yield %"),
        "outputType" => UiText.T("Output type"),
        "allocationPercentage" => UiText.T("Cost allocation %"),
        "sequence" => UiText.T("Sequence"),
        "workCenterId" => UiText.T("Work center"),
        "setupMinutes" => UiText.T("Setup minutes"),
        "runTimeMinutesPerUnit" => UiText.T("Minutes per unit"),
        "instructions" => UiText.T("Instructions"),
        "settings" => UiText.T("Company settings"),
        "stockManaged" => UiText.T("Stock managed"),
        "reasonCode" => UiText.T("Reason code"),
        "note" => UiText.T("Note"),
        "startedQuantity" => UiText.T("Started quantity"),
        "completedQuantity" => UiText.T("Completed quantity"),
        "rejectedQuantity" => UiText.T("Rejected quantity"),
        "operationSequence" => UiText.T("Operation"),
        "reason" => UiText.T("Reason"),
        "status" => UiText.T("Status"),
        "revisionId" => UiText.T("Revision"),
        "revisionCode" => UiText.T("Revision code"),
        "effectiveFrom" => UiText.T("Effective from"),
        "effectiveTo" => UiText.T("Effective to"),
        "plannedStart" => UiText.T("Planned start"),
        "plannedFinish" => UiText.T("Planned finish"),
        "plannedQuantity" => UiText.T("Planned quantity"),
        "definitionRevisionId" => UiText.T("Definition revision"),
        "facilityId" => UiText.T("Facility"),
        "legalEntityId" => UiText.T("Legal entity"),
        "departmentId" => UiText.T("Department"),
        "requiredDate" => UiText.T("Required date"),
        "needDate" => UiText.T("Need date"),
        "dueDate" => UiText.T("Due date"),
        "runKey" => UiText.T("Run key"),
        "horizonStart" => UiText.T("Horizon start"),
        "horizonEnd" => UiText.T("Horizon end"),
        "parentLotId" => UiText.T("Parent output lot"),
        "outputLotId" => UiText.T("New output lot"),
        "reworkQuantity" => UiText.T("Rework quantity"),
        "warehouseId" => UiText.T("Warehouse"),
        "storageLocationId" => UiText.T("Storage location"),
        "lotId" => UiText.T("Lot"),
        "lotCode" => UiText.T("Lot code"),
        "serialCode" => UiText.T("Serial code"),
        "overrideReason" => UiText.T("Override reason"),
        "reportedAt" => UiText.T("Report date"),
        "reportedAtReason" => UiText.T("Date exception reason"),
        "progressOverrideReason" => UiText.T("Progress override reason"),
        "qualityHeld" => UiText.T("Quality held quantity"),
        "blocked" => UiText.T("Blocked quantity"),
        "inspectionIds" => UiText.T("Inspections"),
        "nonconformanceIds" => UiText.T("Nonconformances"),
        "version" => UiText.T("Version"),
        "Idempotency-Key" => UiText.T("Idempotency key"),
        "materialLineId" => UiText.T("Material line"),
        "plannedOutputPercentage" => UiText.T("Planned output %"),
        "parentLotIds" => UiText.T("Parent lots"),
        "serialId" => UiText.T("Serial"),
        "date" => UiText.T("Date"),
        "facility" => UiText.T("Facility"),
        "dates" => UiText.T("Planned dates"),
        "definition" => UiText.T("Definition"),
        "revision" => UiText.T("Revision"),
        "model" => UiText.T("Production model"),
        "legalEntity" => UiText.T("Legal entity"),
        "authorization" => UiText.T("Authorization"),
        _ => SplitWords(field),
    };

    private static string SplitWords(string field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return UiText.T("Field");
        }

        var spaced = string.Concat(field.Select((character, index) =>
            index > 0 && char.IsUpper(character) && !char.IsUpper(field[index - 1])
                ? $" {character}"
                : character.ToString()));

        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }
}
