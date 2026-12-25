using ManufacturingWorks.Contracts;
using Microsoft.EntityFrameworkCore;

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

        var views = await ViewsAsync(database, [rfq], cancellationToken);
        return views[0];
    }

    internal static async Task<List<RfqView>> ViewsAsync(
        ProcurementDbContext database,
        IReadOnlyList<Rfq> rfqs,
        CancellationToken cancellationToken)
    {
        if (rfqs.Count == 0)
        {
            return [];
        }

        var tenantId = rfqs[0].TenantId;
        var rfqIds = rfqs.Select(x => x.Id).ToList();

        var allLines = await database.RfqLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && rfqIds.Contains(x.RfqId))
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        var allQuotations = await database.SupplierQuotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && rfqIds.Contains(x.RfqId))
            .ToListAsync(cancellationToken);

        var quotationIds = allQuotations.Select(x => x.Id).ToList();

        var allQuotationLines = quotationIds.Count == 0
            ? []
            : await database.SupplierQuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && quotationIds.Contains(x.SupplierQuotationId))
                .ToListAsync(cancellationToken);

        var linesByRfq = allLines
            .GroupBy(x => x.RfqId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var quotationsByRfq = allQuotations
            .GroupBy(x => x.RfqId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var quotationLinesByQuotation = allQuotationLines
            .GroupBy(x => x.SupplierQuotationId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var result = new List<RfqView>(rfqs.Count);

        foreach (var rfq in rfqs)
        {
            var lines = linesByRfq.TryGetValue(rfq.Id, out var rfqLines) ? rfqLines : [];
            var quotations = quotationsByRfq.TryGetValue(rfq.Id, out var rfqQuotations) ? rfqQuotations : [];

            var quotationViews = quotations
                .SelectMany(quotation =>
                    quotationLinesByQuotation.TryGetValue(quotation.Id, out var qLines)
                        ? qLines.Select(line => new SupplierQuotationView(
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
                            quotation.ReceivedAt))
                        : [])
                .OrderBy(x => x.SupplierId)
                .ThenBy(x => x.RfqLineId)
                .ToList();

            result.Add(new RfqView(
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
                quotationViews));
        }

        return result;
    }
}
