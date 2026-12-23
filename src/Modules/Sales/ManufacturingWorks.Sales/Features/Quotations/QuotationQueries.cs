using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class QuotationQueries
{
    internal static Task<Quotation?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken) =>
        database.Quotations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == quotationId,
                cancellationToken);

    internal static Task<QuotationRevision?> FindRevisionAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        database.QuotationRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.QuotationId == quotationId && x.Id == revisionId,
                cancellationToken);

    internal static Task<QuotationRevision?> CurrentRevisionAsync(
        SalesDbContext database,
        Guid tenantId,
        Quotation quotation,
        CancellationToken cancellationToken) =>
        database.QuotationRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.QuotationId == quotation.Id && x.Id == quotation.CurrentRevisionId,
                cancellationToken);

    internal static async Task<Quotation> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.quotations
            WHERE tenant_id = {tenantId} AND id = {quotationId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Quotations
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == quotationId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");
    }

    internal static async Task<QuotationRevision> LockRevisionAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.quotation_revisions
            WHERE tenant_id = {tenantId} AND quotation_id = {quotationId} AND id = {revisionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.QuotationRevisions
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.QuotationId == quotationId && x.Id == revisionId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
    }

    internal static Task<List<QuotationRevisionLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        database.QuotationRevisionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revisionId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static Task<List<QuotationRevisionLine>> TrackedLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        database.QuotationRevisionLines
            .Where(x => x.TenantId == tenantId && x.RevisionId == revisionId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static QuotationView View(
        Quotation quotation,
        QuotationRevision revision,
        IEnumerable<QuotationRevisionLine> lines) => new(
        quotation.Id,
        quotation.DocumentNumber,
        quotation.LegalEntityId,
        quotation.CustomerId,
        quotation.Status,
        quotation.QuotationDate,
        quotation.RequestedDeliveryDate,
        quotation.ValidityEndDate,
        quotation.Currency,
        Format.Money(quotation.TotalAmount, quotation.Currency),
        quotation.AcceptedAt,
        quotation.RejectedAt,
        quotation.RejectionReason,
        LineViews(lines),
        quotation.Version,
        quotation.CurrentRevisionId,
        revision.RevisionNumber);

    internal static QuotationRevisionView RevisionView(
        Quotation quotation,
        QuotationRevision revision,
        IEnumerable<QuotationRevisionLine> lines) => new(
        revision.Id,
        revision.QuotationId,
        quotation.DocumentNumber,
        quotation.LegalEntityId,
        quotation.CustomerId,
        revision.RevisionNumber,
        revision.Status,
        quotation.CurrentRevisionId == revision.Id,
        revision.QuotationDate,
        revision.RequestedDeliveryDate,
        revision.ValidityEndDate,
        revision.Currency,
        Format.Money(revision.TotalAmount, revision.Currency),
        revision.AcceptedAt,
        revision.RejectedAt,
        revision.RejectionReason,
        LineViews(lines),
        revision.CreatedBy,
        revision.CreatedAt,
        revision.UpdatedAt,
        revision.Version);

    private static IReadOnlyList<QuotationLineView> LineViews(IEnumerable<QuotationRevisionLine> lines) =>
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new QuotationLineView(
                line.Id,
                line.LineNumber,
                line.ItemId,
                Format.Quantity(line.Quantity, line.Uom),
                line.Uom,
                Format.Money(line.UnitPrice, line.Currency),
                line.PriceSource,
                line.PriceReferenceId,
                line.PriceListCode,
                line.PriceBreakMinimumQuantity is { } breakMinimum ? Format.Quantity(breakMinimum, line.Uom) : null,
                line.DiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.AppliedMaxDiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.DiscountOverrideActorId,
                line.DiscountOverrideReason,
                line.Currency,
                Format.Money(line.LineAmount, line.Currency)))
            .ToList();

    internal static async Task<QuotationView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken)
    {
        var quotation = await FindAsync(database, tenantId, quotationId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");
        var revision = await database.QuotationRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.QuotationId == quotationId && x.Id == quotation.CurrentRevisionId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
        var lines = await LinesAsync(database, tenantId, revision.Id, cancellationToken);
        return View(quotation, revision, lines);
    }
}
