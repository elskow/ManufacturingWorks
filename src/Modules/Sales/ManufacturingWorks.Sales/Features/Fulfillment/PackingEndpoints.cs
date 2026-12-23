using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class PackingEndpoints
{
    internal static async Task<IResult> Get(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var delivery = await DeliveryRequestQueries.FindAsync(database, tenantId, deliveryRequestId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");

        await scopeAuthorizer.Demand(SalesPermissions.Read, delivery.LegalEntityId, cancellationToken);
        var view = await DeliveryFulfillmentQueries.PackingViewAsync(database, tenantId, deliveryRequestId, cancellationToken);
        context.SetVersionHeader(delivery.Version);
        return Results.Ok(view);
    }

    internal static async Task<IResult> Record(
        Guid deliveryRequestId,
        RecordPackingRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (body.Packages is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.SALES_PACKING_INVALID,
                "At least one package is required.",
                new Dictionary<string, string> { ["packages"] = "At least one package." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, deliveryRequestId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, delivery.WarehouseId, cancellationToken);
        request.RequireVersion(delivery.Version);

        if (delivery.StockPostingId is not null || DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A posted delivery cannot record packing.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (delivery.Status is not (DeliveryRequestStatuses.PackedReady or DeliveryRequestStatuses.Packed))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot record packing.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            deliveryRequestId,
            cancellationToken);
        var deliveryLinesById = deliveryLines.ToDictionary(x => x.Id);
        var pickTask = await database.PickTasks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.DeliveryRequestId == deliveryRequestId
                && x.Status == PickTaskStatuses.Completed)
            .OrderByDescending(x => x.CompletedAt)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.SALES_PACKING_INVALID,
                "Packing requires a completed pick task for the delivery request.",
                new Dictionary<string, string> { ["deliveryRequestId"] = deliveryRequestId.ToString() });
        var pickTaskLines = await database.PickTaskLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PickTaskId == pickTask.Id)
            .ToListAsync(cancellationToken);
        var pickLinesByDeliveryLine = pickTaskLines
            .GroupBy(x => x.DeliveryRequestLineId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var existingPackages = await database.PackRecords
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.PackedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var existingById = existingPackages.ToDictionary(x => x.Id);
        var existingPackageIds = existingPackages.Select(x => x.Id).ToList();
        var existingLines = existingPackageIds.Count == 0
            ? []
            : await database.PackRecordLines
                .Where(x => x.TenantId == tenantId && existingPackageIds.Contains(x.PackRecordId))
                .ToListAsync(cancellationToken);
        var existingLinesById = existingLines.ToDictionary(x => x.Id);

        var finalPackages = existingPackages.ToDictionary(x => x.Id, x => x);
        var finalLines = existingLines.ToDictionary(x => x.Id, x => x);
        var payloadPackageIds = new HashSet<Guid>();
        var itemCache = new Dictionary<Guid, ItemSnapshot>();

        for (var packageIndex = 0; packageIndex < body.Packages.Count; packageIndex++)
        {
            var payload = body.Packages[packageIndex];
            var field = $"packages[{packageIndex}]";
            PackRecord? existing = null;

            if (payload.Id is { } packageId && packageId != Guid.Empty)
            {
                if (!payloadPackageIds.Add(packageId))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PACKING_INVALID,
                        "A package identifier may appear only once in the request.",
                        new Dictionary<string, string> { [$"{field}.id"] = "Duplicate package identifier." });
                }

                if (!existingById.TryGetValue(packageId, out existing))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "The pack record does not belong to this delivery request.",
                        new Dictionary<string, string> { [$"{field}.id"] = packageId.ToString() });
                }

                if (payload.Version is { } version && version != existing.Version)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                        $"The pack record is at version {existing.Version}.",
                        new Dictionary<string, string> { [$"{field}.version"] = existing.Version.ToString(CultureInfo.InvariantCulture) });
                }
            }

            var packageType = Format.Text(payload.PackageType, $"{field}.packageType", 64, true);
            var packageQuantity = ParsePackageQuantity(payload.Quantity, $"{field}.quantity");
            var grossWeight = ParseGrossWeight(payload.GrossWeight, $"{field}.grossWeight");
            var dimensionsText = Format.Text(payload.Dimensions, $"{field}.dimensions", 128, false);
            var dimensions = string.IsNullOrWhiteSpace(dimensionsText) ? null : dimensionsText;

            if (payload.Contents is not { Count: > 0 })
            {
                throw new Rejection(
                    RejectionCodes.SALES_PACKING_INVALID,
                    "Every package requires at least one content line.",
                    new Dictionary<string, string> { [$"{field}.contents"] = "At least one content line." });
            }

            var packageIdValue = existing?.Id ?? Guid.NewGuid();
            var packageNumber = existing?.PackageNumber;

            if (packageNumber is null)
            {
                var allocated = await numbering.Allocate(
                    new DocumentNumberRequest("Sales", "pack_record", delivery.LegalEntityId),
                    cancellationToken);
                packageNumber = allocated.Value;
            }

            var newLines = new List<PackRecordLine>(payload.Contents.Count);
            var contentKeys = new HashSet<(Guid DeliveryRequestLineId, Guid? LotId, Guid? SerialId)>();

            for (var contentIndex = 0; contentIndex < payload.Contents.Count; contentIndex++)
            {
                var content = payload.Contents[contentIndex];
                var contentField = $"{field}.contents[{contentIndex}]";

                if (!deliveryLinesById.TryGetValue(content.DeliveryRequestLineId, out var deliveryLine))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "The content line does not belong to this delivery request.",
                        new Dictionary<string, string>
                        {
                            [$"{contentField}.deliveryRequestLineId"] = content.DeliveryRequestLineId.ToString(),
                        });
                }

                var quantity = SalesFormat.ParseQuantity(content.Quantity, deliveryLine.Uom, $"{contentField}.quantity");
                var pickedLines = pickLinesByDeliveryLine.GetValueOrDefault(deliveryLine.Id, []);
                var expectedLotId = pickedLines.Select(x => x.LotId).FirstOrDefault(x => x is not null) ?? deliveryLine.LotId;
                var expectedSerialId = pickedLines.Select(x => x.SerialId).FirstOrDefault(x => x is not null) ?? deliveryLine.SerialId;
                var lotId = content.LotId ?? expectedLotId;
                var serialId = content.SerialId ?? expectedSerialId;

                if (content.LotId is { } requestedLot && expectedLotId is { } expectedLot && requestedLot != expectedLot)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_MISMATCH,
                        "The packed lot does not match the picked lot of the delivery line.",
                        new Dictionary<string, string> { [$"{contentField}.lotId"] = expectedLot.ToString() });
                }

                if (content.SerialId is { } requestedSerial && expectedSerialId is { } expectedSerial && requestedSerial != expectedSerial)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                        "The packed serial number does not match the picked serial of the delivery line.",
                        new Dictionary<string, string> { [$"{contentField}.serialId"] = expectedSerial.ToString() });
                }

                if (!contentKeys.Add((deliveryLine.Id, lotId, serialId)))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PACKING_INVALID,
                        "A package cannot repeat the same delivery line, lot, and serial combination.",
                        new Dictionary<string, string> { [$"{contentField}.deliveryRequestLineId"] = "Duplicate content line." });
                }

                if (!itemCache.TryGetValue(deliveryLine.ItemId, out var item))
                {
                    item = await items.Get(tenantId, deliveryLine.ItemId, cancellationToken);
                    itemCache[deliveryLine.ItemId] = item;
                }

                SalesItems.EnsureTracking(item, quantity.Value, lotId, serialId, contentField);
                newLines.Add(new PackRecordLine
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    PackRecordId = packageIdValue,
                    DeliveryRequestLineId = deliveryLine.Id,
                    ItemId = deliveryLine.ItemId,
                    LotId = lotId,
                    SerialId = serialId,
                    Quantity = Amounts.RoundQuantity(quantity.Value),
                    Uom = deliveryLine.Uom,
                });
            }

            var package = new PackRecord
            {
                Id = packageIdValue,
                TenantId = tenantId,
                Version = existing is null ? 1 : existing.Version + 1,
                LegalEntityId = delivery.LegalEntityId,
                DeliveryRequestId = delivery.Id,
                PackageNumber = packageNumber,
                PackageType = packageType,
                Quantity = packageQuantity,
                GrossWeight = grossWeight,
                Dimensions = dimensions,
                PackedBy = session.UserId,
                PackedAt = now,
            };

            finalPackages[packageIdValue] = package;

            foreach (var oldLine in finalLines.Values.Where(x => x.PackRecordId == packageIdValue).ToList())
            {
                finalLines.Remove(oldLine.Id);
            }

            foreach (var line in newLines)
            {
                finalLines[line.Id] = line;
            }
        }

        foreach (var deliveryLine in deliveryLines)
        {
            var packed = Amounts.RoundQuantity(finalLines.Values
                .Where(line => line.DeliveryRequestLineId == deliveryLine.Id)
                .Sum(line => line.Quantity));
            var limit = Amounts.RoundQuantity(deliveryLine.RequestedQuantity);

            if (packed > limit)
            {
                throw new Rejection(
                    RejectionCodes.SALES_PACKING_INVALID,
                    "Total packed quantity cannot exceed the delivery line quantity.",
                    new Dictionary<string, string>
                    {
                        ["deliveryRequestLineId"] = deliveryLine.Id.ToString(),
                        ["quantity.value"] = limit.ToString("0.000000"),
                    });
            }
        }

        var packingComplete = deliveryLines.Count > 0
            && deliveryLines.All(line => Amounts.RoundQuantity(finalLines.Values
                .Where(packedLine => packedLine.DeliveryRequestLineId == line.Id)
                .Sum(packedLine => packedLine.Quantity)) >= Amounts.RoundQuantity(line.RequestedQuantity));
        var nextStatus = packingComplete
            ? DeliveryRequestStatuses.Packed
            : DeliveryRequestStatuses.PackedReady;
        var updatedDelivery = delivery with
        {
            Status = nextStatus,
            Version = delivery.Version + 1,
            UpdatedAt = now,
        };

        var newPackageIds = finalPackages.Keys.Where(id => !existingById.ContainsKey(id)).ToList();
        var updatedPackageIds = finalPackages.Keys.Where(existingById.ContainsKey).ToList();

        foreach (var packageId in newPackageIds)
        {
            database.PackRecords.Add(finalPackages[packageId]);
        }

        foreach (var packageId in updatedPackageIds)
        {
            database.Entry(existingById[packageId]).CurrentValues.SetValues(finalPackages[packageId]);
        }

        foreach (var existingLine in existingLines)
        {
            if (!finalLines.ContainsKey(existingLine.Id))
            {
                database.PackRecordLines.Remove(existingLine);
            }
        }

        foreach (var finalLine in finalLines.Values)
        {
            if (!existingLinesById.ContainsKey(finalLine.Id))
            {
                database.PackRecordLines.Add(finalLine);
            }
        }

        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);

        var eventId = Guid.NewGuid();
        var requestedPackages = body.Packages
            .Select((_, index) => index)
            .ToList();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PackRecorded",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    delivery.SalesOrderId,
                    delivery.LegalEntityId,
                    deliveryStatus = updatedDelivery.Status,
                    packingComplete,
                    packageIds = finalPackages.Keys.ToList(),
                    packages = finalPackages.Values.Select(pack => new
                    {
                        packRecordId = pack.Id,
                        pack.PackageNumber,
                        pack.PackageType,
                        pack.Quantity,
                        pack.GrossWeight,
                        pack.Dimensions,
                        contents = finalLines.Values
                            .Where(line => line.PackRecordId == pack.Id)
                            .Select(line => new
                            {
                                line.Id,
                                line.DeliveryRequestLineId,
                                line.ItemId,
                                line.LotId,
                                line.SerialId,
                                line.Quantity,
                                line.Uom,
                            }),
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "packed",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                null,
                new
                {
                    delivery.DocumentNumber,
                    deliveryStatus = updatedDelivery.Status,
                    packingComplete,
                    packageIds = finalPackages.Keys.ToList(),
                    requestedPackageCount = requestedPackages.Count,
                }),
            cancellationToken);

        var view = await DeliveryFulfillmentQueries.PackingViewAsync(
            database,
            tenantId,
            deliveryRequestId,
            cancellationToken);
        context.SetVersionHeader(updatedDelivery.Version);
        return Results.Ok(view);
    }

    private static decimal ParsePackageQuantity(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 1m;
        }

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_PACKING_INVALID,
                "Package quantity must be a positive number.",
                new Dictionary<string, string> { [field] = "Greater than zero." });
        }

        return Amounts.RoundQuantity(value);
    }

    private static decimal? ParseGrossWeight(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_PACKING_INVALID,
                "Gross weight must be zero or greater.",
                new Dictionary<string, string> { [field] = "Zero or greater." });
        }

        return Amounts.RoundQuantity(value);
    }
}
