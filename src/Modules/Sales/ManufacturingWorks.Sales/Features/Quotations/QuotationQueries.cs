using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

    internal static Task<List<QuotationLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken) =>
        database.QuotationLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.QuotationId == quotationId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static QuotationView View(Quotation quotation, IEnumerable<QuotationLine> lines) => new(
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
                line.DiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.AppliedMaxDiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.DiscountOverrideActorId,
                line.DiscountOverrideReason,
                line.Currency,
                Format.Money(line.LineAmount, line.Currency)))
            .ToList(),
        quotation.Version);

    internal static async Task<QuotationView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken)
    {
        var quotation = await FindAsync(database, tenantId, quotationId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");

        var lines = await LinesAsync(database, tenantId, quotationId, cancellationToken);
        return View(quotation, lines);
    }
}
