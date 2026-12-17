using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemCompanySettingsWriteRequest(
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string? DefaultTaxCode);

internal static class ItemCompanySettingsGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        var entityId = legalEntityId
            ?? throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A legal entity is required to read company settings.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var settings = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == entityId,
                cancellationToken);

        httpContext.SetVersionHeader(item.Version);
        return Results.Ok(new ItemReadResponse(
            MasterDataSupport.View(item),
            settings is null ? null : MasterDataSupport.SettingsView(settings)));
    }
}

internal static class ItemCompanySettingsGetByLegalEntityEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var settings = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == legalEntityId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The company settings do not exist.");

        httpContext.SetVersionHeader(settings.Version);
        return Results.Ok(MasterDataSupport.SettingsView(settings));
    }
}

internal static class ItemCompanySettingsPutEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid? legalEntityId,
        ItemCompanySettingsWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        CancellationToken cancellationToken)
    {
        return await ItemCompanySettingsWrite.Execute(
            itemId,
            legalEntityId ?? Guid.Empty,
            request,
            database,
            httpContext,
            auditTrail,
            legalEntities,
            cancellationToken);
    }
}

internal static class ItemCompanySettingsPutByLegalEntityEndpoint
{
    internal static Task<IResult> Handle(
        Guid itemId,
        Guid legalEntityId,
        ItemCompanySettingsWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        CancellationToken cancellationToken) =>
        ItemCompanySettingsWrite.Execute(itemId, legalEntityId, request, database, httpContext, auditTrail, legalEntities, cancellationToken);
}

internal static class ItemCompanySettingsWrite
{
    internal static async Task<IResult> Execute(
        Guid itemId,
        Guid legalEntityId,
        ItemCompanySettingsWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await MasterDataSupport.RequireLegalEntity(legalEntities, tenantId, legalEntityId, cancellationToken);
        await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var defaultTaxCode = MasterDataSupport.TaxCode(request.DefaultTaxCode);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await CurrencyCatalog.SeedAsync(database, tenantId, cancellationToken);

        var existing = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == legalEntityId,
                cancellationToken);

        ItemCompanySetting settings;
        object? before = null;

        if (existing is null)
        {
            settings = new ItemCompanySetting
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ItemId = itemId,
                LegalEntityId = legalEntityId,
                Purchasable = request.Purchasable,
                Sellable = request.Sellable,
                StockManaged = request.StockManaged,
                DefaultTaxCode = defaultTaxCode,
                Version = 1,
            };

            database.ItemCompanySettings.Add(settings);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The company settings were created concurrently.");
            }
        }
        else
        {
            var expectedVersion = MasterDataSupport.VersionOrCurrent(httpContext.Request, existing.Version);
            before = MasterDataSupport.SettingsView(existing);

            if (existing.Purchasable == request.Purchasable
                && existing.Sellable == request.Sellable
                && existing.StockManaged == request.StockManaged
                && existing.DefaultTaxCode == defaultTaxCode)
            {
                await transaction.CommitAsync(cancellationToken);
                httpContext.SetVersionHeader(existing.Version);
                return Results.Ok(MasterDataSupport.SettingsView(existing));
            }

            settings = existing with
            {
                Purchasable = request.Purchasable,
                Sellable = request.Sellable,
                StockManaged = request.StockManaged,
                DefaultTaxCode = defaultTaxCode,
                Version = existing.Version + 1,
            };

            var updated = await database.ItemCompanySettings
                .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Purchasable, settings.Purchasable)
                        .SetProperty(x => x.Sellable, settings.Sellable)
                        .SetProperty(x => x.StockManaged, settings.StockManaged)
                        .SetProperty(x => x.DefaultTaxCode, settings.DefaultTaxCode)
                        .SetProperty(x => x.Version, settings.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }
        }

        await auditTrail.Append(
            new AuditEntry(
                "item.company-settings.upsert",
                "item_company_settings",
                settings.Id,
                legalEntityId,
                before,
                MasterDataSupport.SettingsView(settings)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(settings.Version);
        return Results.Ok(MasterDataSupport.SettingsView(settings));
    }
}
