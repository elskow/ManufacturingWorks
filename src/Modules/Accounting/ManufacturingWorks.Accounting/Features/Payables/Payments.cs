using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record SupplierPaymentAllocationRequest(Guid SupplierInvoiceId, MoneyPayload? Amount);

internal sealed record SupplierPaymentCreateRequest(
    Guid SupplierId,
    Guid LegalEntityId,
    string? BankAccountCode,
    DateOnly PaymentDate,
    string? Currency,
    MoneyPayload? Amount,
    List<SupplierPaymentAllocationRequest>? Allocations,
    string? WithholdingTaxCode = null);

internal sealed record SupplierPaymentAllocationView(Guid SupplierInvoiceId, MoneyView Amount);

internal sealed record SupplierPaymentView(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    Guid LegalEntityId,
    string BankAccountCode,
    DateOnly PaymentDate,
    string Currency,
    string Status,
    MoneyView PaidAmount,
    string? WithholdingTaxCode,
    MoneyView? WithholdingTaxBase,
    MoneyView? WithholdingTaxAmount,
    MoneyView NetCashAmount,
    Guid? WithholdingAccountId,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierPaymentAllocationView> Allocations);

internal static partial class SupplierPaymentsEndpoints
{

    private static List<(Guid InvoiceId, decimal Amount)> ParseAllocations(
        List<SupplierPaymentAllocationRequest>? bodyAllocations,
        decimal paymentAmount,
        string currency)
    {
        if (bodyAllocations is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "A supplier payment requires at least one allocation.",
                new Dictionary<string, string> { ["allocations"] = "At least one allocation." });
        }

        var allocations = new List<(Guid InvoiceId, decimal Amount)>(bodyAllocations.Count);
        var seen = new HashSet<Guid>();
        var total = 0m;

        for (var index = 0; index < bodyAllocations.Count; index++)
        {
            var allocation = bodyAllocations[index] ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "An allocation may not be null.",
                new Dictionary<string, string> { [$"allocations[{index}]"] = "Required." });

            if (allocation.SupplierInvoiceId == Guid.Empty || !seen.Add(allocation.SupplierInvoiceId))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "Allocations reference distinct supplier invoices.",
                    new Dictionary<string, string> { [$"allocations[{index}].supplierInvoiceId"] = "Distinct and required." });
            }

            var amount = AccountingFormat.ParseAmount(allocation.Amount, $"allocations[{index}].amount");
            Subledger.EnsureAmountCurrency(allocation.Amount, currency, $"allocations[{index}].amount");

            if (amount <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation requires a positive amount.",
                    new Dictionary<string, string> { [$"allocations[{index}].amount"] = "Greater than zero." });
            }

            total += amount;
            allocations.Add((allocation.SupplierInvoiceId, amount));
        }

        total = Amounts.RoundMoney(total);

        if (total > paymentAmount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "The allocations exceed the payment amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = paymentAmount.ToString("0.0000"),
                    ["allocated"] = total.ToString("0.0000"),
                });
        }

        return allocations;
    }

    private static async Task<(string? Code, decimal? Base, decimal? Amount, Guid? AccountId)> ResolveWithholdingAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string? requestedCode,
        decimal allocatedBase,
        decimal paymentAmount,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedCode))
        {
            return (null, null, null, null);
        }

        var code = Subledger.RequiredText(requestedCode, "withholdingTaxCode", 32).ToUpperInvariant();

        var taxCode = await database.TaxCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Code == code
                    && x.IsActive,
                cancellationToken);

        if (taxCode is null || !string.Equals(taxCode.Kind, "withholding", StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                "withholdingTaxCode must reference an active withholding tax code for the legal entity.",
                new Dictionary<string, string> { ["withholdingTaxCode"] = code });
        }

        if (taxCode.Rate <= 0m || taxCode.Rate > 1m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                "The withholding tax code rate must be greater than 0 and at most 1.",
                new Dictionary<string, string> { ["withholdingTaxCode"] = code });
        }

        if (taxCode.AccountId is not { } accountId)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                "The withholding tax code has no routing account.",
                new Dictionary<string, string> { ["withholdingTaxCode"] = code });
        }

        var accountActive = await database.Accounts
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Id == accountId
                    && x.IsActive,
                cancellationToken);

        if (!accountActive)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                "The withholding tax code routing account is not active in the legal entity chart of accounts.",
                new Dictionary<string, string> { ["withholdingTaxCode"] = code });
        }

        var withholdingBase = Amounts.RoundMoney(allocatedBase);
        var withholding = Amounts.RoundMoney(withholdingBase * taxCode.Rate);

        if (withholding <= 0m || withholding >= paymentAmount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                "The withholding tax amount must be greater than 0 and less than the payment amount.",
                new Dictionary<string, string>
                {
                    ["withholdingTaxCode"] = code,
                    ["amount"] = paymentAmount.ToString("0.0000"),
                    ["withholdingTaxAmount"] = withholding.ToString("0.0000"),
                });
        }

        return (code, withholdingBase, withholding, accountId);
    }

    private static async Task ValidateInvoicesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        string currency,
        IReadOnlyList<(Guid InvoiceId, decimal Amount)> allocations,
        CancellationToken cancellationToken)
    {
        var ids = allocations.Select(x => x.InvoiceId).Distinct().ToList();

        var invoices = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToListAsync(cancellationToken);

        var byId = invoices.ToDictionary(x => x.Id);

        foreach (var allocation in allocations)
        {
            if (!byId.TryGetValue(allocation.InvoiceId, out var invoice))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != legalEntityId
                || invoice.SupplierId != supplierId
                || invoice.Currency != currency)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references an invoice of another supplier, legal entity, or currency.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references a draft supplier invoice.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            if (allocation.Amount > invoice.OpenAmount)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_EXCEEDS_OPEN,
                    "An allocation exceeds the supplier invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["supplierInvoiceId"] = invoice.Id.ToString(),
                        ["openAmount"] = invoice.OpenAmount.ToString("0.0000"),
                    });
            }
        }
    }

    private static async Task<SupplierPaymentView> ViewAsync(
        AccountingDbContext database,
        SupplierPayment payment,
        CancellationToken cancellationToken)
    {
        var allocations = await AllocationsAsync(database, payment.TenantId, [payment.Id], cancellationToken);
        return View(payment, allocations.GetValueOrDefault(payment.Id) ?? []);
    }

    private static async Task<Dictionary<Guid, List<SupplierPaymentAllocation>>> AllocationsAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> paymentIds,
        CancellationToken cancellationToken)
    {
        if (paymentIds.Count == 0)
        {
            return [];
        }

        var identifiers = paymentIds.ToList();
        var rows = await database.SupplierPaymentAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.SupplierPaymentId))
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.SupplierPaymentId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static SupplierPaymentView View(
        SupplierPayment payment,
        IReadOnlyList<SupplierPaymentAllocation> allocations) => new(
        payment.Id,
        payment.Number,
        payment.SupplierId,
        payment.LegalEntityId,
        payment.BankAccountCode,
        payment.PaymentDate,
        payment.Currency,
        payment.Status,
        Format.Money(payment.Amount, payment.Currency),
        payment.WithholdingTaxCode,
        payment.WithholdingTaxBase is { } withholdingBase ? Format.Money(withholdingBase, payment.Currency) : null,
        payment.WithholdingTaxAmount is { } withholdingAmount ? Format.Money(withholdingAmount, payment.Currency) : null,
        Format.Money(payment.NetCashAmount, payment.Currency),
        payment.WithholdingAccountId,
        payment.JournalEntryId,
        payment.PostedAt,
        payment.Version,
        allocations.Select(allocation => new SupplierPaymentAllocationView(
            allocation.SupplierInvoiceId,
            Format.Money(allocation.Amount, payment.Currency))).ToList());
}
