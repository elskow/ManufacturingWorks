using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class InventorySettingsEndpoint
{
    internal static async Task<IResult> Get(
        Guid? legalEntityId,
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for inventory settings.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(InventoryPermissions.AdjustManage, entityId, cancellationToken);
        await legalEntities.Get(entityId, cancellationToken);

        var settings = await LoadAsync(database, session.RequiredTenantId, entityId, cancellationToken);

        return Results.Ok(View(entityId, settings));
    }

    internal static async Task<IResult> Update(
        UpdateInventorySettingsRequest body,
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An inventory settings body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await scopeAuthorizer.Demand(InventoryPermissions.AdjustManage, body.LegalEntityId, cancellationToken);
        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var transitTimeoutDays = ValidateDays(body.TransitTimeoutDays, "transitTimeoutDays");
        var reservationExpiryDays = ValidateDays(body.ReservationExpiryDays, "reservationExpiryDays");
        var requestedValuationMethod = body.ValuationMethod is null
            ? null
            : InventoryValuationMethods.Normalize(body.ValuationMethod);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var existing = await database.InventorySettings
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == body.LegalEntityId,
                cancellationToken);
        var currentValuationMethod = InventoryValuationMethods.DefaultOr(existing?.ValuationMethod);
        var valuationMethod = requestedValuationMethod ?? currentValuationMethod;

        if (!string.Equals(currentValuationMethod, valuationMethod, StringComparison.Ordinal))
        {
            await EnsureValuationMethodChangeableAsync(
                database,
                tenantId,
                body.LegalEntityId,
                cancellationToken);
        }

        InventorySetting updated;

        if (existing is null)
        {
            updated = new InventorySetting
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = body.LegalEntityId,
                TransitTimeoutDays = transitTimeoutDays,
                ReservationExpiryDays = reservationExpiryDays,
                ValuationMethod = valuationMethod,
                Version = 1,
                CreatedAt = now,
                UpdatedAt = now,
            };
            database.InventorySettings.Add(updated);
        }
        else
        {
            updated = existing with
            {
                TransitTimeoutDays = transitTimeoutDays,
                ReservationExpiryDays = reservationExpiryDays,
                ValuationMethod = valuationMethod,
                Version = existing.Version + 1,
                UpdatedAt = now,
            };
            database.Entry(existing).CurrentValues.SetValues(updated);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The inventory settings were updated by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The inventory settings were updated by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "InventorySetting",
                updated.Id,
                body.LegalEntityId,
                existing is null
                    ? null
                    : new
                    {
                        existing.TransitTimeoutDays,
                        existing.ReservationExpiryDays,
                        existing.ValuationMethod,
                        existing.Version,
                    },
                new
                {
                    updated.TransitTimeoutDays,
                    updated.ReservationExpiryDays,
                    updated.ValuationMethod,
                    updated.Version,
                }),
            cancellationToken);

        return Results.Ok(View(body.LegalEntityId, updated));
    }

    private static async Task EnsureValuationMethodChangeableAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var hasBalance = await database.StockBalances
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Quantity != 0,
                cancellationToken);

        if (!hasBalance)
        {
            hasBalance = await database.StockValuations
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == legalEntityId
                        && (x.Quantity != 0 || x.Value != 0),
                    cancellationToken);
        }

        if (!hasBalance)
        {
            hasBalance = await database.InventoryCostLayers
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == legalEntityId
                        && x.RemainingQuantity > 0,
                    cancellationToken);
        }

        if (hasBalance)
        {
            throw new Rejection(
                InventoryValuationMethods.LockedCode,
                "The valuation method cannot change while the legal entity has stock on hand or remaining cost layers.",
                new Dictionary<string, string> { ["valuationMethod"] = "Stock must be zero before changing valuation." });
        }
    }

    private static Task<InventorySetting?> LoadAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken) =>
        database.InventorySettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId,
                cancellationToken);

    private static int ValidateDays(int? value, string field)
    {
        if (value is not { } days
            || days < InventorySettingDefaults.MinimumDays
            || days > InventorySettingDefaults.MaximumDays)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be between {InventorySettingDefaults.MinimumDays} and {InventorySettingDefaults.MaximumDays} days.",
                new Dictionary<string, string>
                {
                    [field] = $"Between {InventorySettingDefaults.MinimumDays} and {InventorySettingDefaults.MaximumDays} days.",
                });
        }

        return days;
    }

    private static InventorySettingsView View(Guid legalEntityId, InventorySetting? settings) => new(
        legalEntityId,
        settings?.TransitTimeoutDays ?? InventorySettingDefaults.TransitTimeoutDays,
        settings?.ReservationExpiryDays ?? InventorySettingDefaults.ReservationExpiryDays,
        InventoryValuationMethods.DefaultOr(settings?.ValuationMethod),
        settings?.Version ?? 0,
        settings?.UpdatedAt);
}
