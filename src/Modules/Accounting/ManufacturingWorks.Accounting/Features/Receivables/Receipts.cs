using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerReceiptAllocationRequest(Guid CustomerInvoiceId, MoneyPayload? Amount);

internal sealed record CustomerReceiptCreateRequest(
    Guid CustomerId,
    Guid LegalEntityId,
    string? BankAccountCode,
    DateOnly ValueDate,
    string? Currency,
    MoneyPayload? Amount,
    List<CustomerReceiptAllocationRequest>? Allocations);

internal sealed record CustomerReceiptAllocationView(Guid CustomerInvoiceId, MoneyView Amount);

internal sealed record CustomerReceiptView(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    Guid LegalEntityId,
    string BankAccountCode,
    DateOnly ValueDate,
    string Currency,
    string Status,
    MoneyView ReceivedAmount,
    MoneyView UnappliedAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerReceiptAllocationView> Allocations);

internal static partial class CustomerReceiptsEndpoints
{
    private static List<(Guid InvoiceId, decimal Amount)> ParseAllocations(
        List<CustomerReceiptAllocationRequest>? bodyAllocations,
        decimal receiptAmount,
        string currency)
    {
        if (bodyAllocations is null || bodyAllocations.Count == 0)
        {
            return [];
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

            if (allocation.CustomerInvoiceId == Guid.Empty || !seen.Add(allocation.CustomerInvoiceId))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "Allocations reference distinct customer invoices.",
                    new Dictionary<string, string> { [$"allocations[{index}].customerInvoiceId"] = "Distinct and required." });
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
            allocations.Add((allocation.CustomerInvoiceId, amount));
        }

        total = Amounts.RoundMoney(total);

        if (total > receiptAmount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "The allocations exceed the receipt amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = receiptAmount.ToString("0.0000"),
                    ["allocated"] = total.ToString("0.0000"),
                });
        }

        return allocations;
    }

    private static async Task ValidateInvoicesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid customerId,
        string currency,
        IReadOnlyList<(Guid InvoiceId, decimal Amount)> allocations,
        CancellationToken cancellationToken)
    {
        if (allocations.Count == 0)
        {
            return;
        }

        var ids = allocations.Select(x => x.InvoiceId).Distinct().ToList();

        var invoices = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToListAsync(cancellationToken);

        var byId = invoices.ToDictionary(x => x.Id);

        foreach (var allocation in allocations)
        {
            if (!byId.TryGetValue(allocation.InvoiceId, out var invoice))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != legalEntityId
                || invoice.CustomerId != customerId
                || invoice.Currency != currency)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references an invoice of another customer, legal entity, or currency.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references a draft customer invoice.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            if (allocation.Amount > invoice.OpenAmount)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_EXCEEDS_OPEN,
                    "An allocation exceeds the customer invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["customerInvoiceId"] = invoice.Id.ToString(),
                        ["openAmount"] = invoice.OpenAmount.ToString("0.0000"),
                    });
            }
        }
    }

    private static async Task<CustomerReceiptView> ViewAsync(
        AccountingDbContext database,
        CustomerReceipt receipt,
        CancellationToken cancellationToken)
    {
        var allocations = await AllocationsAsync(database, receipt.TenantId, [receipt.Id], cancellationToken);
        return View(receipt, allocations.GetValueOrDefault(receipt.Id) ?? []);
    }

    private static async Task<Dictionary<Guid, List<CustomerReceiptAllocation>>> AllocationsAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> receiptIds,
        CancellationToken cancellationToken)
    {
        if (receiptIds.Count == 0)
        {
            return [];
        }

        var identifiers = receiptIds.ToList();
        var rows = await database.CustomerReceiptAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.CustomerReceiptId))
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.CustomerReceiptId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static CustomerReceiptView View(
        CustomerReceipt receipt,
        IReadOnlyList<CustomerReceiptAllocation> allocations) => new(
        receipt.Id,
        receipt.Number,
        receipt.CustomerId,
        receipt.LegalEntityId,
        receipt.BankAccountCode,
        receipt.ValueDate,
        receipt.Currency,
        receipt.Status,
        Format.Money(receipt.Amount, receipt.Currency),
        Format.Money(receipt.UnappliedAmount, receipt.Currency),
        receipt.JournalEntryId,
        receipt.PostedAt,
        receipt.Version,
        allocations.Select(allocation => new CustomerReceiptAllocationView(
            allocation.CustomerInvoiceId,
            Format.Money(allocation.Amount, receipt.Currency))).ToList());
}
