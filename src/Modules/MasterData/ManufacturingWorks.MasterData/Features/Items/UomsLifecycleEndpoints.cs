using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal sealed record UomUpdateRequest(string? Code, string? Name, bool? IsActive);

internal static class UomUsage
{
    internal static async Task<bool> IsInUseAsync(
        MasterDataDbContext database,
        IEnumerable<IUomUsageReader> documentUsage,
        Guid tenantId,
        string uomCode,
        CancellationToken cancellationToken)
    {
        if (await database.Items
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.BaseUomCode == uomCode, cancellationToken))
        {
            return true;
        }

        if (await database.ItemCompanySettings
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && (x.PurchasingUomCode == uomCode || x.SalesUomCode == uomCode),
                cancellationToken))
        {
            return true;
        }

        if (await database.ItemUomConversions
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.UomCode == uomCode, cancellationToken))
        {
            return true;
        }

        foreach (var reader in documentUsage)
        {
            if (await reader.HasActiveDocumentLinesAsync(tenantId, uomCode, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }
}

internal static class UomsUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        UomUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        IEnumerable<IUomUsageReader> documentUsage,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);
        var currentCode = MasterDataSupport.Code(uomCode, "uomCode");
        var uom = await database.Uoms
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == currentCode, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The unit of measure does not exist.");

        if (request.Code is null && request.Name is null && request.IsActive is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["name"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, uom.Version);
        var code = request.Code is null ? uom.Code : MasterDataSupport.Code(request.Code);
        var name = request.Name is null ? uom.Name : MasterDataSupport.Name(request.Name, 80);
        var isActive = request.IsActive ?? uom.IsActive;
        var renaming = code != uom.Code;
        var deactivating = uom.IsActive && !isActive;

        if (renaming && await database.Uoms.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.Code == code && x.Id != uom.Id,
                cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        if ((renaming || deactivating)
            && await UomUsage.IsInUseAsync(database, documentUsage, tenantId, uom.Code, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_UOM_IN_USE,
                "The unit of measure is referenced by master data or an active document.",
                new Dictionary<string, string> { ["uomCode"] = uom.Code });
        }

        if (!renaming && !deactivating && isActive == uom.IsActive && name == uom.Name)
        {
            httpContext.SetVersionHeader(uom.Version);
            return Results.Ok(MasterDataSupport.UomView(uom));
        }

        var after = uom with
        {
            Code = code,
            Name = name,
            IsActive = isActive,
            Version = uom.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        int updated;

        try
        {
            updated = await database.Uoms
                .Where(x => x.Id == uom.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Code, after.Code)
                        .SetProperty(x => x.Name, after.Name)
                        .SetProperty(x => x.IsActive, after.IsActive)
                        .SetProperty(x => x.Version, after.Version),
                    cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {uom.Version}.",
                new Dictionary<string, string> { ["version"] = uom.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "uom.update",
                "uom",
                uom.Id,
                Guid.Empty,
                MasterDataSupport.UomView(uom),
                MasterDataSupport.UomView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.UomView(after));
    }
}

internal static class UomsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        IEnumerable<IUomUsageReader> documentUsage,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);
        var code = MasterDataSupport.Code(uomCode, "uomCode");
        var uom = await database.Uoms
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The unit of measure does not exist.");
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, uom.Version);

        if (!uom.IsActive)
        {
            httpContext.SetVersionHeader(uom.Version);
            return Results.Ok(MasterDataSupport.UomView(uom));
        }

        if (await UomUsage.IsInUseAsync(database, documentUsage, tenantId, uom.Code, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_UOM_IN_USE,
                "The unit of measure is referenced by master data or an active document.",
                new Dictionary<string, string> { ["uomCode"] = uom.Code });
        }

        var after = uom with
        {
            IsActive = false,
            Version = uom.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Uoms
            .Where(x => x.Id == uom.Id && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {uom.Version}.",
                new Dictionary<string, string> { ["version"] = uom.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "uom.deactivate",
                "uom",
                uom.Id,
                Guid.Empty,
                MasterDataSupport.UomView(uom),
                MasterDataSupport.UomView(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.UomView(after));
    }
}

internal static class UomsReactivateEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);
        var code = MasterDataSupport.Code(uomCode, "uomCode");
        var uom = await database.Uoms
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The unit of measure does not exist.");
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, uom.Version);

        if (uom.IsActive)
        {
            httpContext.SetVersionHeader(uom.Version);
            return Results.Ok(MasterDataSupport.UomView(uom));
        }

        var after = uom with
        {
            IsActive = true,
            Version = uom.Version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Uoms
            .Where(x => x.Id == uom.Id && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, true)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {uom.Version}.",
                new Dictionary<string, string> { ["version"] = uom.Version.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "uom.reactivate",
                "uom",
                uom.Id,
                Guid.Empty,
                MasterDataSupport.UomView(uom),
                MasterDataSupport.UomView(after)),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.UomView(after));
    }
}
