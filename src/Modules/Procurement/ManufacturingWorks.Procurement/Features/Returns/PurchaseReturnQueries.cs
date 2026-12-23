using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseReturnQueries
{
    internal static Task<PurchaseReturn?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken) =>
        database.PurchaseReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == purchaseReturnId,
                cancellationToken);

    internal static Task<List<PurchaseReturnLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken) =>
        database.PurchaseReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseReturnId == purchaseReturnId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static PurchaseReturnView View(PurchaseReturn purchaseReturn, PurchaseReturnLine line) => new(
        purchaseReturn.Id,
        purchaseReturn.Version,
        purchaseReturn.DocumentNumber,
        purchaseReturn.LegalEntityId,
        purchaseReturn.PurchaseOrderId,
        line.PurchaseOrderLineId,
        purchaseReturn.Status,
        Format.Quantity(line.Quantity, line.Uom),
        line.ReasonCode,
        line.StorageLocationId,
        purchaseReturn.StockPostingId is { } postingId ? [postingId] : [],
        purchaseReturn.AccountingReference,
        purchaseReturn.CreatedBy,
        purchaseReturn.CreatedAt,
        line.Ownership,
        line.OwnerPartyId);

    internal static async Task<PurchaseReturnView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken)
    {
        var purchaseReturn = await FindAsync(database, tenantId, purchaseReturnId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");

        var lines = await LinesAsync(database, tenantId, purchaseReturnId, cancellationToken);
        return View(purchaseReturn, lines.First());
    }
}
