using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;

namespace ManufacturingWorks.Sales;

internal sealed record CustomerInvoiceAttempt(
    CustomerInvoiceResult? Invoice,
    string? FailureCode,
    IReadOnlyDictionary<Guid, string> TaxCodes,
    string IdempotencyKey);

internal static class CustomerInvoiceAttempts
{
    internal static async Task<CustomerInvoiceAttempt> RunAsync(
        IItemCatalog items,
        ICustomerInvoicing invoicing,
        DeliveryRequest delivery,
        SalesOrder order,
        IReadOnlyList<DeliveryRequestLine> lines,
        CancellationToken cancellationToken)
    {
        var idempotencyKey = $"sales:CustomerInvoiceRequest:{delivery.Id}:{delivery.Version}";
        var taxCodes = new Dictionary<Guid, string>();

        try
        {
            var itemIds = lines.Select(x => x.ItemId).Distinct().ToArray();
            var settingsByItem = (await items.GetCompanySettingsMany(itemIds, delivery.LegalEntityId, cancellationToken))
                .ToDictionary(x => x.ItemId);

            foreach (var itemId in itemIds)
            {
                if (!settingsByItem.TryGetValue(itemId, out var settings)
                    || string.IsNullOrWhiteSpace(settings.DefaultTaxCode))
                {
                    return new CustomerInvoiceAttempt(null, RejectionCodes.SALES_TAX_CODE_MISSING, taxCodes, idempotencyKey);
                }

                taxCodes[itemId] = settings.DefaultTaxCode;
            }

            var invoice = await invoicing.RequestInvoice(
                new ContractCustomerInvoiceRequest(
                    idempotencyKey,
                    delivery.LegalEntityId,
                    order.CustomerId,
                    delivery.Id,
                    delivery.DocumentNumber,
                    delivery.ShipDate,
                    order.Currency,
                    null,
                    lines
                        .Select(line => new CustomerInvoiceLine(
                            line.ItemId,
                            line.RequestedQuantity,
                            line.Uom,
                            SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent),
                            taxCodes[line.ItemId],
                            null))
                        .ToList()),
                cancellationToken);

            return new CustomerInvoiceAttempt(invoice, null, taxCodes, idempotencyKey);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Rejection rejection)
        {
            return new CustomerInvoiceAttempt(null, rejection.Code, taxCodes, idempotencyKey);
        }
        catch (Exception)
        {
            return new CustomerInvoiceAttempt(null, RejectionCodes.SALES_INVOICE_UNAVAILABLE, taxCodes, idempotencyKey);
        }
    }
}
