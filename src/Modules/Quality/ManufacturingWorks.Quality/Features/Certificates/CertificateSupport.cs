using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

internal static class CertificateStatuses
{
    internal const string Draft = "draft";
    internal const string Issued = "issued";
    internal const string Voided = "voided";

    internal static readonly string[] All =
    [
        Draft,
        Issued,
        Voided,
    ];

    internal static string EnsureFilter(string? status)
    {
        var normalized = (status ?? "").Trim().ToLowerInvariant();

        if (normalized.Length == 0)
        {
            return "";
        }

        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Status must be draft, issued, or voided.",
                new Dictionary<string, string> { ["status"] = "draft, issued, or voided." });
        }

        return normalized;
    }
}

internal static class CertificateSnapshots
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    internal static string Serialize(CertificateSnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot, Options);

    internal static CertificateSnapshot? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CertificateSnapshot>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal static class CertificateSupport
{
    internal static Guid EffectiveLot(Inspection inspection, Guid? requestedLotId)
    {
        if (requestedLotId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "lotId is required when supplied.",
                new Dictionary<string, string> { ["lotId"] = "A lot identifier is required." });
        }

        var inspectionLot = inspection.LotId is { } existing && existing != Guid.Empty
            ? existing
            : (Guid?)null;

        if (inspectionLot is { } requiredLot
            && requestedLotId is { } suppliedLot
            && suppliedLot != requiredLot)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "The certificate lot must match the inspection lot.",
                new Dictionary<string, string> { ["lotId"] = requiredLot.ToString() });
        }

        var lotId = requestedLotId ?? inspectionLot;

        if (lotId is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "A certificate of analysis requires a lot.",
                new Dictionary<string, string> { ["lotId"] = "Required." });
        }

        return lotId.Value;
    }

    internal static async Task<CertificateSnapshot> SnapshotAsync(
        QualityDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        ITrackingDirectory tracking,
        ILotContextReader lotContexts,
        Guid tenantId,
        Inspection inspection,
        Guid lotId,
        CancellationToken cancellationToken)
    {
        if (inspection.Status != QualityStatuses.InspectionPassed)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "Only a passed inspection can produce a certificate of analysis.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var characteristics = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == inspection.PlanRevisionId)
            .OrderBy(x => x.LineNumber)
            .ThenBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var results = await database.InspectionResults
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.InspectionId == inspection.Id)
            .ToListAsync(cancellationToken);

        var sampleCount = Math.Max(inspection.SampleCount, 1);
        var expectedPairs = characteristics.Count * sampleCount;
        var sampleNumbers = Enumerable.Range(1, sampleCount).ToHashSet();
        var resultsByPair = results.ToDictionary(x => (x.CharacteristicId, x.SampleNumber));

        if (characteristics.Count == 0
            || results.Count != expectedPairs
            || resultsByPair.Count != expectedPairs
            || results.Any(x => !sampleNumbers.Contains(x.SampleNumber))
            || characteristics.Any(x => sampleNumbers.Any(sample => !resultsByPair.ContainsKey((x.Id, sample))))
            || results.Any(x => !x.Passed))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "The inspection must have a passing result for every expected characteristic and sample before a certificate can be issued.",
                new Dictionary<string, string>
                {
                    ["expectedResults"] = expectedPairs.ToString(CultureInfo.InvariantCulture),
                    ["recordedResults"] = results.Count.ToString(CultureInfo.InvariantCulture),
                });
        }

        var lotContext = await lotContexts.GetLotContext(lotId, inspection.LegalEntityId, cancellationToken);

        if (lotContext is null
            || lotContext.LotId != lotId
            || lotContext.ItemId != inspection.ItemId
            || lotContext.LegalEntityId != inspection.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "The lot is not recorded for this item and legal entity.",
                new Dictionary<string, string> { ["lotId"] = lotId.ToString() });
        }

        var lot = await tracking.FindLot(lotId, cancellationToken);

        if (lot is null || lot.ItemId != inspection.ItemId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "The lot is not recorded for this item and legal entity.",
                new Dictionary<string, string> { ["lotId"] = lotId.ToString() });
        }

        var item = await items.Get(tenantId, inspection.ItemId, cancellationToken);
        var entity = await legalEntities.Get(inspection.LegalEntityId, cancellationToken);

        var equipmentIds = results
            .Where(x => x.EquipmentId is not null)
            .Select(x => x.EquipmentId!.Value)
            .Distinct()
            .ToList();

        var equipmentCodes = equipmentIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await database.MeasurementEquipment
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && equipmentIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);

        var snapshotResults = new List<CertificateSnapshotResult>(expectedPairs);

        foreach (var characteristic in characteristics)
        {
            for (var sampleNumber = 1; sampleNumber <= sampleCount; sampleNumber++)
            {
                var result = resultsByPair[(characteristic.Id, sampleNumber)];
                string? equipmentCode = null;

                if (result.EquipmentId is { } equipmentId
                    && equipmentCodes.TryGetValue(equipmentId, out var foundEquipmentCode))
                {
                    equipmentCode = foundEquipmentCode;
                }

                snapshotResults.Add(new CertificateSnapshotResult(
                    characteristic.Code,
                    characteristic.CharacteristicType,
                    characteristic.Uom,
                    characteristic.LowerLimit is { } lower ? QualityFormat.Plain(lower) : null,
                    characteristic.UpperLimit is { } upper ? QualityFormat.Plain(upper) : null,
                    result.MeasuredValue is { } measured ? QualityFormat.Plain(measured) : null,
                    result.Observation,
                    result.Passed,
                    equipmentCode,
                    sampleNumber));
            }
        }

        var distinctEquipmentCodes = snapshotResults
            .Where(x => !string.IsNullOrWhiteSpace(x.EquipmentCode))
            .Select(x => x.EquipmentCode!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var legalEntityName = string.IsNullOrWhiteSpace(entity.LegalEntityName)
            ? entity.LegalEntityId.ToString()
            : entity.LegalEntityName;

        return new CertificateSnapshot(
            legalEntityName,
            item.Code,
            item.Name,
            lot.Code,
            inspection.InspectionNumber,
            snapshotResults,
            distinctEquipmentCodes);
    }
}
