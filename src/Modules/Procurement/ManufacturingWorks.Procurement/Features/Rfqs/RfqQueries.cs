using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class RfqQueries
{
    internal static Task<Rfq?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken) =>
        database.Rfqs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == rfqId, cancellationToken);

    internal static async Task<Rfq?> LockAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.rfqs
            WHERE tenant_id = {tenantId} AND id = {rfqId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Rfqs
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == rfqId, cancellationToken);
    }

    internal static Task<List<RfqLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken) =>
        database.RfqLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfqId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<RfqView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken)
    {
        var rfq = await FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No RFQ matches the identifier.");

        var lines = await LinesAsync(database, tenantId, rfqId, cancellationToken);
        var quotations = await database.SupplierQuotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfqId)
            .ToListAsync(cancellationToken);

        var quotationIds = quotations.Select(x => x.Id).ToList();

        var quotationLines = quotationIds.Count == 0
            ? []
            : await database.SupplierQuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && quotationIds.Contains(x.SupplierQuotationId))
                .ToListAsync(cancellationToken);

        var quotationById = quotations.ToDictionary(x => x.Id);

        var views = quotationLines
            .Where(x => quotationById.ContainsKey(x.SupplierQuotationId))
            .Select(line =>
            {
                var quotation = quotationById[line.SupplierQuotationId];
                return new SupplierQuotationView(
                    line.Id,
                    quotation.Id,
                    quotation.RfqId,
                    line.RfqLineId,
                    quotation.SupplierId,
                    Format.Money(line.UnitPrice, line.Currency),
                    line.Uom,
                    line.DeliveryDate,
                    line.PaymentTermsCode,
                    quotation.Status,
                    quotation.ReceivedAt);
            })
            .OrderBy(x => x.SupplierId)
            .ThenBy(x => x.RfqLineId)
            .ToList();

        return new RfqView(
            rfq.Id,
            rfq.Version,
            rfq.DocumentNumber,
            rfq.LegalEntityId,
            rfq.Status,
            rfq.ResponseDeadline,
            rfq.InvitedSupplierIds,
            rfq.CreatedAt,
            rfq.UpdatedAt,
            lines
                .Select(line => new RfqLineView(
                    line.Id,
                    line.LineNumber,
                    line.ItemId,
                    Format.Quantity(line.Quantity, line.Uom),
                    line.PurchaseRequisitionLineId))
                .ToList(),
            views);
    }
}
