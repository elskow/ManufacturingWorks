using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class SalesReturnQueries
{
    internal static Task<SalesReturn?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesReturnId,
                cancellationToken);

    internal static async Task<SalesReturn> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.sales_returns
            WHERE tenant_id = {tenantId} AND id = {salesReturnId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.SalesReturns
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesReturnId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales return matches the identifier.");
    }

    internal static Task<List<SalesReturnLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalesReturnId == salesReturnId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static SalesReturnView View(SalesReturn salesReturn, IEnumerable<SalesReturnLine> lines) => new(
        salesReturn.Id,
        salesReturn.DocumentNumber,
        salesReturn.SalesOrderId,
        salesReturn.DeliveryRequestId,
        salesReturn.CustomerId,
        salesReturn.LegalEntityId,
        salesReturn.Status,
        salesReturn.Reason,
        salesReturn.AuthorizedAt,
        salesReturn.StockPostingId,
        salesReturn.StockPostingNumber,
        salesReturn.CreditNoteId,
        salesReturn.AccountingReference,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new SalesReturnLineView(
                line.Id,
                line.LineNumber,
                line.SalesOrderLineId,
                line.DeliveryRequestLineId,
                line.ItemId,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.Uom,
                Format.Quantity(line.Quantity, line.Uom),
                Format.Money(line.UnitPrice, line.Currency),
                Format.Money(line.LineAmount, line.Currency)))
            .ToList(),
        salesReturn.Version);

    internal static async Task<SalesReturnView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken)
    {
        var salesReturn = await FindAsync(database, tenantId, salesReturnId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales return matches the identifier.");

        var lines = await LinesAsync(database, tenantId, salesReturnId, cancellationToken);
        return View(salesReturn, lines);
    }
}
