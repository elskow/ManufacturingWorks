using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class CustomerInvoiceRequestQueries
{
    internal static Task<CustomerInvoiceRequest?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid invoiceRequestId,
        CancellationToken cancellationToken) =>
        database.CustomerInvoiceRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == invoiceRequestId,
                cancellationToken);

    internal static Task<CustomerInvoiceRequest?> FindByDeliveryAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken) =>
        database.CustomerInvoiceRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId,
                cancellationToken);

    internal static Task<List<CustomerInvoiceRequestLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid invoiceRequestId,
        CancellationToken cancellationToken) =>
        database.CustomerInvoiceRequestLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerInvoiceRequestId == invoiceRequestId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static CustomerInvoiceRequestView View(
        CustomerInvoiceRequest request,
        IEnumerable<CustomerInvoiceRequestLine> lines) => new(
        request.Id,
        request.SalesOrderId,
        request.DeliveryRequestId,
        request.CustomerId,
        request.LegalEntityId,
        request.Currency,
        request.PaymentTermsCode,
        request.TaxRegistration,
        Format.Money(request.NetAmount, request.Currency),
        Format.Money(request.TaxAmount, request.Currency),
        Format.Money(request.TotalAmount, request.Currency),
        request.Status,
        request.InvoiceDate,
        request.RequestedAt,
        request.FailureCode,
        request.InvoiceId,
        request.InvoiceNumber,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new CustomerInvoiceRequestLineView(
                line.Id,
                line.LineNumber,
                line.SalesOrderLineId,
                line.ItemId,
                Format.Quantity(line.Quantity, line.Uom),
                Format.Money(line.UnitPrice, request.Currency),
                Format.Money(line.LineAmount, request.Currency),
                line.TaxCode))
            .ToList());

    internal static async Task<CustomerInvoiceRequestView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid invoiceRequestId,
        CancellationToken cancellationToken)
    {
        var request = await FindAsync(database, tenantId, invoiceRequestId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice request matches the identifier.");

        var lines = await LinesAsync(database, tenantId, invoiceRequestId, cancellationToken);
        return View(request, lines);
    }
}

