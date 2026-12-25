using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseRequisitionsEndpoints
{
    private const string ReplenishmentOperation = "purchase_requisition_replenishment";

    internal static async Task<IResult> FromBelowMinimum(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IStockAvailabilityReader availability,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreateReplenishmentRequisitionRequest body,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A replenishment requisition body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        if (body.ItemIds is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "At least one item is required.",
                new Dictionary<string, string> { ["itemIds"] = "At least one item." });
        }

        var itemIds = body.ItemIds.Distinct().ToArray();

        if (itemIds.Any(id => id == Guid.Empty))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Every item identifier must be non-empty.",
                new Dictionary<string, string> { ["itemIds"] = "Non-empty identifiers." });
        }

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, body.LegalEntityId, cancellationToken);

        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = ProcurementRequest.RequestFingerprint(body);
        var replay = await ProcurementRequest.FindIdempotencyAsync(
            database,
            tenantId,
            ReplenishmentOperation,
            idempotencyKey,
            fingerprint,
            cancellationToken);

        if (replay is not null)
        {
            return await CreatedAsync(database, tenantId, replay.ResourceId, context, cancellationToken);
        }

        var notes = Format.Text(body.Notes, "notes", 500, false);
        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);
        var pricingDate = ProcurementFormat.BusinessDate(entity.TimeZone, now);
        var requiredDate = body.RequiredDate is { } requested
            ? Format.EnsureDate(requested, "requiredDate")
            : pricingDate;
        var purchasable = await ProcurementItems.LoadPurchasableAsync(
            items,
            tenantId,
            body.LegalEntityId,
            itemIds,
            cancellationToken);
        var availableByItem = (await availability.GetMany(body.LegalEntityId, itemIds, cancellationToken))
            .GroupBy(row => row.ItemId)
            .ToDictionary(
                group => group.Key,
                group => Amounts.RoundQuantity(group.Sum(row => row.Available)));

        var requisitionId = Guid.NewGuid();
        var lines = new List<PurchaseRequisitionLine>();
        var lineNumber = 1;

        foreach (var itemId in itemIds)
        {
            var (item, settings) = purchasable.Ensure(itemId);
            var quantity = ReplenishmentCalculator.OrderQuantity(
                availableByItem.GetValueOrDefault(itemId),
                settings.SafetyStockQuantity,
                settings.MinimumOrderQuantity,
                settings.LotMultipleQuantity);

            if (quantity is not { } orderQuantity)
            {
                continue;
            }

            var resolved = await ProcurementPricing.ResolvePurchaseAsync(
                priceResolver,
                new PriceQuery(
                    tenantId,
                    body.LegalEntityId,
                    Guid.Empty,
                    item.ItemId,
                    pricingDate,
                    item.BaseUom),
                cancellationToken);
            ProcurementFormat.EnsureCurrency(
                resolved.UnitPrice,
                resolved.CurrencyCode,
                entity.BaseCurrency,
                "lines.estimatedUnitPrice.currency");

            lines.Add(new PurchaseRequisitionLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PurchaseRequisitionId = requisitionId,
                LineNumber = lineNumber++,
                ItemId = item.ItemId,
                Quantity = orderQuantity,
                Uom = item.BaseUom,
                EstimatedUnitPrice = resolved.UnitPrice,
                Currency = entity.BaseCurrency,
                NeedDate = requiredDate,
                PeggedDemandRef = null
            });
        }

        if (lines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "No selected item is below its safety stock.",
                new Dictionary<string, string> { ["itemIds"] = "At least one item must be below safety stock." });
        }

        var total = Amounts.RoundMoney(lines.Sum(line => line.Quantity * line.EstimatedUnitPrice));
        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_requisition", body.LegalEntityId),
            cancellationToken);
        var requisition = new PurchaseRequisition
        {
            Id = requisitionId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            DepartmentId = null,
            RequesterId = session.UserId,
            Status = PurchaseRequisitionStatuses.Draft,
            RequiredDate = requiredDate,
            Source = ProcurementSources.Replenishment,
            PeggedDemandRef = null,
            EstimatedTotal = total,
            Currency = entity.BaseCurrency,
            ApprovalInstanceId = null,
            ApprovalInstanceNumber = 0,
            RejectionReason = null,
            CreatedAt = now,
            UpdatedAt = now
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PurchaseRequisitions.Add(requisition);
        database.PurchaseRequisitionLines.AddRange(lines);
        ProcurementRequest.AddIdempotencyKey(
            database,
            tenantId,
            ReplenishmentOperation,
            idempotencyKey,
            fingerprint,
            requisition.Id,
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await database.IdempotencyKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Operation == ReplenishmentOperation && x.Key == idempotencyKey,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            ProcurementRequest.EnsureIdempotencyFingerprint(existing, fingerprint);
            return await CreatedAsync(database, tenantId, existing.ResourceId, context, cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                null,
                new
                {
                    requisition.DocumentNumber,
                    requisition.Source,
                    requisition.RequiredDate,
                    lineCount = lines.Count,
                    requisition.EstimatedTotal,
                    notes = notes.Length == 0 ? null : notes
                }),
            cancellationToken);

        context.SetVersionHeader(requisition.Version);
        return Results.Created(
            $"/api/v1/purchase-requisitions/{requisition.Id}",
            PurchaseRequisitionQueries.View(requisition, lines));
    }

    private static async Task<IResult> CreatedAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var view = await PurchaseRequisitionQueries.ViewAsync(database, tenantId, requisitionId, cancellationToken);
        context.SetVersionHeader(view.Version);
        return Results.Created($"/api/v1/purchase-requisitions/{view.Id}", view);
    }
}
