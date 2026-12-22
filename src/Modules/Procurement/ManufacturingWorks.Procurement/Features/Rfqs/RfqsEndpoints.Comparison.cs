using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;
internal static partial class RfqsEndpoints
{
    internal static async Task<IResult> Comparison(
        Guid rfqId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var rfq = await RfqQueries.FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No RFQ matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, rfq.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(rfq.LegalEntityId, cancellationToken);
        var lines = await RfqQueries.LinesAsync(database, tenantId, rfq.Id, cancellationToken);

        var quotations = await database.SupplierQuotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfq.Id)
            .ToListAsync(cancellationToken);

        var quotationIds = quotations.Select(x => x.Id).ToList();

        var quotationLines = quotationIds.Count == 0
            ? []
            : await database.SupplierQuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && quotationIds.Contains(x.SupplierQuotationId))
                .ToListAsync(cancellationToken);

        var quotationById = quotations.ToDictionary(x => x.Id);
        var result = new List<QuotationComparisonLineView>(lines.Count);

        foreach (var line in lines)
        {
            var candidates = quotationLines
                .Where(x => x.RfqLineId == line.Id && quotationById.ContainsKey(x.SupplierQuotationId))
                .Select(x =>
                {
                    var quotation = quotationById[x.SupplierQuotationId];
                    var exclusionCode = ExclusionCode(rfq, quotation, x, entity.BaseCurrency);
                    return new
                    {
                        Quotation = quotation,
                        Line = x,
                        Eligible = exclusionCode is null,
                        exclusionCode,
                    };
                })
                .ToList();

            var ranked = candidates
                .Where(x => x.Eligible)
                .OrderBy(x => x.Line.DeliveryDate)
                .ThenBy(x => x.Line.UnitPrice)
                .ThenBy(x => string.IsNullOrWhiteSpace(x.Line.PaymentTermsCode) ? 1 : 0)
                .ThenBy(x => x.Line.PaymentTermsCode ?? "")
                .ThenBy(x => x.Quotation.SupplierId)
                .ThenBy(x => x.Quotation.Id)
                .Select((x, index) => new QuotationRankingView(
                    x.Quotation.Id,
                    x.Quotation.SupplierId,
                    Format.Money(x.Line.UnitPrice, x.Line.Currency),
                    x.Line.Uom,
                    x.Line.DeliveryDate,
                    x.Line.PaymentTermsCode,
                    index + 1,
                    true,
                    null))
                .ToList();

            ranked.AddRange(candidates
                .Where(x => !x.Eligible)
                .OrderBy(x => x.Quotation.SupplierId)
                .ThenBy(x => x.Quotation.Id)
                .ThenBy(x => x.Line.Id)
                .Select(x => new QuotationRankingView(
                    x.Quotation.Id,
                    x.Quotation.SupplierId,
                    Format.Money(x.Line.UnitPrice, x.Line.Currency),
                    x.Line.Uom,
                    x.Line.DeliveryDate,
                    x.Line.PaymentTermsCode,
                    null,
                    false,
                    x.exclusionCode)));

            result.Add(new QuotationComparisonLineView(
                line.Id,
                line.ItemId,
                Format.Quantity(line.Quantity, line.Uom),
                ranked));
        }

        return Results.Ok(new QuotationComparisonView(rfq.Id, DateTimeOffset.UtcNow, result));
    }

    private static string? ExclusionCode(
        Rfq rfq,
        SupplierQuotation quotation,
        SupplierQuotationLine line,
        string baseCurrency)
    {
        if (!string.Equals(rfq.Status, RfqStatuses.Issued, StringComparison.Ordinal))
        {
            return RejectionCodes.PROCUREMENT_RFQ_CLOSED;
        }

        if (!string.Equals(quotation.Status, "received", StringComparison.Ordinal))
        {
            return ProcurementRejections.QuotationRejected;
        }

        if (quotation.ReceivedAt > rfq.ResponseDeadline)
        {
            return RejectionCodes.PROCUREMENT_RFQ_CLOSED;
        }

        if (!string.Equals(line.Currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED;
        }

        return null;
    }
}
