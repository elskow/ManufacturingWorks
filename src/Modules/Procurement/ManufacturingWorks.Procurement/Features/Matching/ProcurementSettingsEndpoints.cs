using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static class ProcurementSettingsEndpoints
{
    internal static async Task<IResult> Get(
        Guid legalEntityId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        Format.EnsureIdentifier(legalEntityId, "legalEntityId");
        var session = principal.Session();

        await scopeAuthorizer.Demand(
            ProcurementPermissions.MatchOverride,
            legalEntityId,
            cancellationToken);

        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var settings = await database.ProcurementSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.LegalEntityId == legalEntityId,
                cancellationToken);

        return Results.Ok(View(
            legalEntityId,
            settings?.PriceTolerance ?? 0m,
            settings?.QuantityTolerance ?? 0m,
            settings?.OverReceiptTolerancePercent ?? 0m,
            settings?.Version ?? 0,
            settings?.UpdatedAt,
            settings?.UpdatedByUserId));
    }

    internal static async Task<IResult> Update(
        UpdateProcurementSettingsRequest body,
        ProcurementDbContext database,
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
                "A procurement settings body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await scopeAuthorizer.Demand(
            ProcurementPermissions.MatchOverride,
            body.LegalEntityId,
            cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var existing = await database.ProcurementSettings
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == body.LegalEntityId,
                cancellationToken);

        var priceTolerance = ProcurementTolerances.EnsurePriceTolerance(
            body.PriceTolerance ?? existing?.PriceTolerance ?? 0m);
        var quantityTolerance = ProcurementTolerances.EnsureQuantityTolerance(
            body.QuantityTolerance ?? existing?.QuantityTolerance ?? 0m);
        var overReceiptTolerancePercent = ProcurementTolerances.EnsureOverReceiptTolerancePercent(
            body.OverReceiptTolerancePercent ?? existing?.OverReceiptTolerancePercent ?? 0m);

        ProcurementSettings updated;
        if (existing is null)
        {
            updated = new ProcurementSettings
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = body.LegalEntityId,
                PriceTolerance = priceTolerance,
                QuantityTolerance = quantityTolerance,
                OverReceiptTolerancePercent = overReceiptTolerancePercent,
                Version = 1,
                UpdatedAt = now,
                UpdatedByUserId = session.UserId,
            };
            database.ProcurementSettings.Add(updated);
        }
        else
        {
            updated = existing with
            {
                PriceTolerance = priceTolerance,
                QuantityTolerance = quantityTolerance,
                OverReceiptTolerancePercent = overReceiptTolerancePercent,
                Version = existing.Version + 1,
                UpdatedAt = now,
                UpdatedByUserId = session.UserId,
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
                "The procurement settings were updated by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The procurement settings were updated by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "ProcurementSettings",
                updated.Id,
                body.LegalEntityId,
                    existing is null
                    ? null
                    : new
                    {
                        existing.PriceTolerance,
                        existing.QuantityTolerance,
                        existing.OverReceiptTolerancePercent,
                        existing.Version,
                    },
                new
                {
                    updated.PriceTolerance,
                    updated.QuantityTolerance,
                    updated.OverReceiptTolerancePercent,
                    updated.Version,
                }),
            cancellationToken);

        return Results.Ok(View(
            updated.LegalEntityId,
            updated.PriceTolerance,
            updated.QuantityTolerance,
            updated.OverReceiptTolerancePercent,
            updated.Version,
            updated.UpdatedAt,
            updated.UpdatedByUserId));
    }

    private static ProcurementSettingsView View(
        Guid legalEntityId,
        decimal priceTolerance,
        decimal quantityTolerance,
        decimal overReceiptTolerancePercent,
        int version,
        DateTimeOffset? updatedAt,
        Guid? updatedByUserId) =>
        new(
            legalEntityId,
            Amounts.RoundMoney(priceTolerance),
            Amounts.RoundQuantity(quantityTolerance),
            Amounts.RoundMoney(overReceiptTolerancePercent),
            version,
            updatedAt,
            updatedByUserId);
}
