using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class PurchaseRequisitionSuggester(
    ProcurementDbContext database,
    IItemCatalog items,
    IPriceResolver priceResolver,
    ILegalEntityDirectory legalEntities,
    IDocumentNumbering numbering,
    IUomConverter uomConverter,
    IAuditTrail auditTrail) : IPurchaseRequisitionSuggester
{
    private const string Operation = "mrp_purchase_suggestion";

    public async Task<IReadOnlyList<PurchaseSuggestionResult>> Suggest(
        PurchaseSuggestionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty
            || request.LegalEntityId == Guid.Empty
            || request.RequestedByUserId == Guid.Empty
            || request.MaterialPlanId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A tenant, legal entity, requester, and material plan are required.");
        }

        if (request.Suggestions is not { Count: > 0 })
        {
            return [];
        }

        var duplicateKey = request.Suggestions
            .GroupBy(suggestion => suggestion.IdempotencyKey, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicateKey is not null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"Idempotency key {duplicateKey.Key} appears more than once in the suggestion request.");
        }

        foreach (var suggestion in request.Suggestions)
        {
            if (suggestion.PlannedOrderId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every purchase suggestion requires a planned order identifier.");
            }

            if (string.IsNullOrWhiteSpace(suggestion.IdempotencyKey) || suggestion.IdempotencyKey.Length > 200)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every purchase suggestion requires an idempotency key of at most 200 characters.");
            }
        }

        var keys = request.Suggestions.Select(suggestion => suggestion.IdempotencyKey).ToList();
        var existingKeys = await LoadExistingKeysAsync(request.TenantId, keys, cancellationToken);
        var existingRequisitions = await LoadExistingRequisitionsAsync(
            request.TenantId,
            existingKeys.Values.Select(key => key.ResourceId).ToList(),
            cancellationToken);

        var results = new Dictionary<string, PurchaseSuggestionResult>(StringComparer.Ordinal);

        foreach (var suggestion in request.Suggestions)
        {
            if (!existingKeys.TryGetValue(suggestion.IdempotencyKey, out var existingKey))
            {
                continue;
            }

            if (!existingRequisitions.TryGetValue(existingKey.ResourceId, out var requisition))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The idempotent purchase requisition no longer exists.");
            }

            results[suggestion.IdempotencyKey] = new PurchaseSuggestionResult(
                suggestion.PlannedOrderId,
                requisition.Id,
                requisition.DocumentNumber);
        }

        var pending = request.Suggestions
            .Where(suggestion => !existingKeys.ContainsKey(suggestion.IdempotencyKey))
            .ToList();

        if (pending.Count == 0)
        {
            return request.Suggestions.Select(suggestion => results[suggestion.IdempotencyKey]).ToList();
        }

        var entity = await legalEntities.GetForTenant(
            request.TenantId,
            request.LegalEntityId,
            cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var purchasable = await ProcurementItems.LoadPurchasableAsync(
            items,
            request.TenantId,
            request.LegalEntityId,
            pending.Select(suggestion => suggestion.ItemId).Distinct().ToArray(),
            cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var pricingDate = ProcurementFormat.BusinessDate(entity.TimeZone, now);
        var created = new List<(PlannedPurchaseSuggestion Suggestion, PurchaseRequisition Requisition, PurchaseRequisitionLine Line)>();

        foreach (var suggestion in pending)
        {
            if (suggestion.ItemId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every purchase suggestion requires an item identifier.");
            }

            if (suggestion.Quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "A suggested purchase quantity must be greater than zero.",
                    new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
            }

            if (suggestion.NeedDate == default)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every purchase suggestion requires a need date.",
                    new Dictionary<string, string> { ["needDate"] = "Required." });
            }

            if (string.IsNullOrWhiteSpace(suggestion.Uom) || suggestion.Uom.Trim().Length > 16)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every purchase suggestion requires a unit of measure of at most 16 characters.",
                    new Dictionary<string, string> { ["uom"] = "Required." });
            }

            var pegged = Format.Text(
                suggestion.PeggedDemandDocument,
                "peggedDemandDocument",
                128,
                false);

            var (_, _, baseQuantity) = await purchasable.EnsureAsync(
                uomConverter,
                suggestion.ItemId,
                Amounts.RoundQuantity(suggestion.Quantity),
                suggestion.Uom.Trim(),
                cancellationToken);
            var resolved = await ProcurementPricing.ResolvePurchaseAsync(
                priceResolver,
                new PriceQuery(
                    request.TenantId,
                    request.LegalEntityId,
                    Guid.Empty,
                    suggestion.ItemId,
                    pricingDate,
                    baseQuantity.Uom),
                cancellationToken);
            ProcurementFormat.EnsureCurrency(resolved.UnitPrice, resolved.CurrencyCode, entity.BaseCurrency, "estimatedUnitPrice.currency");
            var estimatedTotal = Amounts.RoundMoney(baseQuantity.Value * resolved.UnitPrice);

            var allocated = await numbering.Allocate(
                new DocumentNumberRequest("Procurement", "purchase_requisition", request.LegalEntityId),
                cancellationToken);
            var requisitionId = Guid.NewGuid();
            var requisition = new PurchaseRequisition
            {
                Id = requisitionId,
                TenantId = request.TenantId,
                Version = 1,
                DocumentNumber = allocated.Value,
                LegalEntityId = request.LegalEntityId,
                DepartmentId = null,
                RequesterId = request.RequestedByUserId,
                Status = PurchaseRequisitionStatuses.Draft,
                RequiredDate = suggestion.NeedDate,
                Source = ProcurementSources.PlanningSuggestion,
                PeggedDemandRef = pegged.Length == 0 ? null : pegged,
                EstimatedTotal = estimatedTotal,
                Currency = entity.BaseCurrency,
                ApprovalInstanceId = null,
                RejectionReason = null,
                CreatedAt = now,
                UpdatedAt = now,
            };
            var line = new PurchaseRequisitionLine
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                PurchaseRequisitionId = requisitionId,
                LineNumber = 1,
                ItemId = suggestion.ItemId,
                Quantity = baseQuantity.Value,
                Uom = baseQuantity.Uom,
                EstimatedUnitPrice = resolved.UnitPrice,
                Currency = entity.BaseCurrency,
                NeedDate = suggestion.NeedDate,
                PeggedDemandRef = pegged.Length == 0 ? null : pegged,
            };

            created.Add((suggestion, requisition, line));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        foreach (var (suggestion, requisition, line) in created)
        {
            database.PurchaseRequisitions.Add(requisition);
            database.PurchaseRequisitionLines.Add(line);
            database.IdempotencyKeys.Add(new IdempotencyKey
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                Operation = Operation,
                Key = suggestion.IdempotencyKey,
                ResourceId = requisition.Id,
                CreatedAt = now,
            });
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();

            existingKeys = await LoadExistingKeysAsync(request.TenantId, keys, cancellationToken);
            existingRequisitions = await LoadExistingRequisitionsAsync(
                request.TenantId,
                existingKeys.Values.Select(key => key.ResourceId).ToList(),
                cancellationToken);

            var allKeysPresent = request.Suggestions.All(suggestion =>
                existingKeys.ContainsKey(suggestion.IdempotencyKey));
            var allRequisitionsPresent = existingKeys.Values.All(key =>
                existingRequisitions.ContainsKey(key.ResourceId));

            if (!allKeysPresent || !allRequisitionsPresent)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                    "Another request created the same purchase suggestion concurrently.",
                    new Dictionary<string, string> { ["materialPlanId"] = request.MaterialPlanId.ToString() });
            }

            return request.Suggestions
                .Select(suggestion =>
                {
                    var existing = existingKeys[suggestion.IdempotencyKey];
                    var requisition = existingRequisitions[existing.ResourceId];
                    return new PurchaseSuggestionResult(
                        suggestion.PlannedOrderId,
                        requisition.Id,
                        requisition.DocumentNumber);
                })
                .ToList();
        }

        foreach (var (suggestion, requisition, line) in created)
        {
            results[suggestion.IdempotencyKey] = new PurchaseSuggestionResult(
                suggestion.PlannedOrderId,
                requisition.Id,
                requisition.DocumentNumber);
        }

        foreach (var (suggestion, requisition, line) in created)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "suggested",
                    "PurchaseRequisition",
                    requisition.Id,
                    requisition.LegalEntityId,
                    null,
                    new
                    {
                        requisition.DocumentNumber,
                        requisition.Source,
                        requisition.PeggedDemandRef,
                        request.MaterialPlanId,
                        request.PlanningRunKey,
                        suggestion.PlannedOrderId,
                        line.ItemId,
                        line.Quantity,
                        line.Uom,
                        line.NeedDate,
                    }),
                cancellationToken);
        }

        return request.Suggestions.Select(suggestion => results[suggestion.IdempotencyKey]).ToList();
    }

    private async Task<Dictionary<string, IdempotencyKey>> LoadExistingKeysAsync(
        Guid tenantId,
        IReadOnlyCollection<string> keys,
        CancellationToken cancellationToken)
    {
        var rows = await database.IdempotencyKeys
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Operation == Operation && keys.Contains(x.Key))
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(x => x.Key, StringComparer.Ordinal);
    }

    private async Task<Dictionary<Guid, PurchaseRequisition>> LoadExistingRequisitionsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> requisitionIds,
        CancellationToken cancellationToken)
    {
        if (requisitionIds.Count == 0)
        {
            return [];
        }

        var rows = await database.PurchaseRequisitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && requisitionIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(x => x.Id);
    }
}
