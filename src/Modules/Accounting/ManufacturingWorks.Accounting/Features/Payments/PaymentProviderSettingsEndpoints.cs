using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record PaymentProviderSettingRequest(
    Guid LegalEntityId,
    string? Provider,
    string? Environment,
    string? ServerKey,
    bool? IsActive);

internal sealed record PaymentProviderSettingView(
    Guid Id,
    Guid LegalEntityId,
    string Provider,
    string Environment,
    bool IsActive,
    bool HasServerKey,
    DateTimeOffset UpdatedAt,
    int Version);

internal static class PaymentProviderSettingsEndpoints
{
    internal static async Task<IResult> List(
        Guid? legalEntityId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required for payment provider settings.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var session = principal.Session();
        await scopeAuthorizer.Demand(AccountingPermissions.Read, entityId, cancellationToken);

        var rows = await database.PaymentProviderSettings
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId && x.LegalEntityId == entityId)
            .OrderBy(x => x.Provider)
            .ToListAsync(cancellationToken);

        return Results.Ok(rows.Select(View).ToList());
    }

    internal static async Task<IResult> Update(
        PaymentProviderSettingRequest body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        PaymentSecretProtector protector,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A payment provider settings body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, body.LegalEntityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var provider = PaymentProviders.Normalize(body.Provider);
        var existing = await database.PaymentProviderSettings
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Provider == provider,
                cancellationToken);
        var environment = body.Environment is null && existing is not null
            ? existing.Environment
            : PaymentEnvironments.Normalize(body.Environment);
        var serverKey = PaymentIntegrationStore.RequiredServerKey(body.ServerKey, existing is null);
        var isActive = body.IsActive ?? existing?.IsActive ?? true;

        if (existing is not null)
        {
            request.RequireVersion(existing.Version);
        }

        PaymentProviderSetting updated;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (existing is null)
        {
            updated = new PaymentProviderSetting
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = body.LegalEntityId,
                Provider = provider,
                Environment = environment,
                ServerKeyProtected = protector.Protect(serverKey),
                IsActive = isActive,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 1,
            };
            database.PaymentProviderSettings.Add(updated);
        }
        else
        {
            updated = existing with
            {
                Environment = environment,
                ServerKeyProtected = string.IsNullOrEmpty(serverKey) ? existing.ServerKeyProtected : protector.Protect(serverKey),
                IsActive = isActive,
                UpdatedAt = now,
                Version = existing.Version + 1,
            };
            database.Entry(existing).CurrentValues.SetValues(updated);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The payment provider settings were changed by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The payment provider settings were changed by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }

        var view = View(updated);

        await auditTrail.Append(
            new AuditEntry(
                existing is null ? "accounting.payment_provider.created" : "accounting.payment_provider.updated",
                nameof(PaymentProviderSetting),
                updated.Id,
                updated.LegalEntityId,
                existing is null ? null : View(existing),
                view,
                tenantId,
                session.UserId),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(view);
    }

    private static PaymentProviderSettingView View(PaymentProviderSetting setting) => new(
        setting.Id,
        setting.LegalEntityId,
        setting.Provider,
        setting.Environment,
        setting.IsActive,
        !string.IsNullOrWhiteSpace(setting.ServerKeyProtected),
        setting.UpdatedAt,
        setting.Version);
}
