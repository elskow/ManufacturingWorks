using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ContractCreditExposure = ManufacturingWorks.Contracts.Accounting.CreditExposure;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;
using ContractCustomerInvoiceResult = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceResult;
using ContractICreditExposureReader = ManufacturingWorks.Contracts.Accounting.ICreditExposureReader;
using ContractICustomerInvoicing = ManufacturingWorks.Contracts.Accounting.ICustomerInvoicing;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerInvoiceLineRequest(
    Guid ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? Description);

internal sealed record CustomerInvoiceCreateRequest(
    Guid CustomerId,
    Guid LegalEntityId,
    Guid DeliveryId,
    string? DeliveryNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string? TaxRegistration,
    string? Currency,
    Guid? CorrectsInvoiceId,
    List<CustomerInvoiceLineRequest>? Lines);

internal sealed record CustomerInvoiceLineView(
    Guid Id,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyView UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount);

internal sealed record CustomerInvoiceView(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    Guid LegalEntityId,
    Guid DeliveryId,
    string DeliveryNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string? TaxRegistration,
    string Currency,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    MoneyView OutstandingAmount,
    Guid? CorrectsInvoiceId,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerInvoiceLineView> Lines);

internal sealed record CustomerInvoiceLineInput(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    string TaxCode,
    string? Description);

internal sealed record PreparedCustomerInvoice(
    IReadOnlyList<PreparedCustomerInvoiceLine> Lines,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record PreparedCustomerInvoiceLine(
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    decimal NetAmount,
    string TaxCode,
    decimal TaxRate,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record CustomerInvoicePostingResult(CustomerInvoice Invoice, JournalPosting Journal);

internal static partial class CustomerInvoicesEndpoints
{

    private static async Task<CustomerInvoiceView> ViewAsync(
        AccountingDbContext database,
        CustomerInvoice invoice,
        CancellationToken cancellationToken)
    {
        var lines = await CustomerInvoicePosting.LinesAsync(
            database,
            invoice.TenantId,
            [invoice.Id],
            cancellationToken);

        return View(invoice, lines.GetValueOrDefault(invoice.Id) ?? []);
    }

    private static CustomerInvoiceView View(
        CustomerInvoice invoice,
        IReadOnlyList<CustomerInvoiceLine> lines) => new(
        invoice.Id,
        invoice.Number,
        invoice.CustomerId,
        invoice.LegalEntityId,
        invoice.DeliveryId,
        invoice.DeliveryNumber,
        invoice.InvoiceDate,
        invoice.DueDate,
        invoice.PaymentTermsCode,
        invoice.TaxRegistration,
        invoice.Currency,
        invoice.Status,
        Format.Money(invoice.NetAmount, invoice.Currency),
        Format.Money(invoice.TaxAmount, invoice.Currency),
        Format.Money(invoice.GrossAmount, invoice.Currency),
        Format.Money(invoice.OpenAmount, invoice.Currency),
        invoice.CorrectsInvoiceId,
        invoice.JournalEntryId,
        invoice.PostedAt,
        invoice.Version,
        lines.Select(line => new CustomerInvoiceLineView(
            line.Id,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            Format.Money(line.UnitPrice, invoice.Currency),
            line.TaxCode,
            line.TaxRate,
            Format.Money(line.NetAmount, invoice.Currency),
            Format.Money(line.TaxAmount, invoice.Currency),
            Format.Money(line.GrossAmount, invoice.Currency))).ToList());
}
