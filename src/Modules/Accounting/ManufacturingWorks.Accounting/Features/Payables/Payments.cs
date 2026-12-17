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
    List<SupplierPaymentAllocationRequest>? Allocations);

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
        payment.JournalEntryId,
        payment.PostedAt,
        payment.Version,
        allocations.Select(allocation => new SupplierPaymentAllocationView(
            allocation.SupplierInvoiceId,
            Format.Money(allocation.Amount, payment.Currency))).ToList());
}
