using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerReceiptsEndpoints
{
    internal static Task<IResult> Post(
        Guid customerReceiptId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        SubledgerPostingWorkflow.PostAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            fxRates,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            httpContext,
            new SubledgerPostConfig<CustomerReceipt, CustomerReceiptView>(
                customerReceiptId,
                [SubledgerDocuments.CustomerReceipt],
                "No customer receipt matches the identifier.",
                "The customer receipt is already posted.",
                "The customer receipt changed while the request was processed.",
                "The customer receipt was posted concurrently under another identity.",
                "accounting.customer_receipt.post",
                "CustomerReceipt",
                FindReadOnlyAsync: (db, tenantId, receiptId, ct) =>
                    db.CustomerReceipts
                        .AsNoTracking()
                        .FirstOrDefaultAsync(
                            x => x.TenantId == tenantId && x.Id == receiptId,
                            ct),
                LockAsync: Subledger.LockCustomerReceiptAsync,
                GetLegalEntityId: receipt => receipt.LegalEntityId,
                GetStatus: receipt => receipt.Status,
                GetVersion: receipt => receipt.Version,
                GetJournalEntryId: receipt => receipt.JournalEntryId,
                GetCurrency: receipt => receipt.Currency,
                GetPostingDate: receipt => receipt.ValueDate,
                BuildViewAsync: (db, receipt, ct) => ViewAsync(db, receipt, ct),
                ExecuteAsync: async (receipt, context, ct) =>
                {
                    var allocations = await database.CustomerReceiptAllocations
                        .AsNoTracking()
                        .Where(x => x.TenantId == context.TenantId && x.CustomerReceiptId == receipt.Id)
                        .ToListAsync(ct);

                    var allocated = Amounts.RoundMoney(allocations.Sum(x => x.Amount));

                    if (allocated > receipt.Amount)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                            "The allocations exceed the receipt amount.",
                            new Dictionary<string, string>
                            {
                                ["amount"] = receipt.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                                ["allocated"] = allocated.ToString("0.0000", CultureInfo.InvariantCulture)
                            });
                    }

                    var unapplied = Amounts.RoundMoney(receipt.Amount - allocated);

                    var invoices = await Subledger.LockCustomerInvoicesAsync(
                        database,
                        context.TenantId,
                        allocations.Select(x => x.CustomerInvoiceId).Distinct().ToList(),
                        ct);

                    var byId = invoices.ToDictionary(x => x.Id);

                    foreach (var allocation in allocations)
                    {
                        if (!byId.TryGetValue(allocation.CustomerInvoiceId, out var invoice))
                        {
                            throw new Rejection(
                                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                                "No customer invoice matches an allocation.");
                        }

                        ValidateAllocation(
                            invoice,
                            receipt.LegalEntityId,
                            receipt.CustomerId,
                            receipt.Currency,
                            allocation.Amount);

                        var open = Amounts.RoundMoney(invoice.OpenAmount - allocation.Amount);

                        var updated = invoice with
                        {
                            OpenAmount = open,
                            Status = Subledger.InvoiceStatus(invoice.GrossAmount, open),
                            Version = invoice.Version + 1
                        };

                        database.Entry(invoice).CurrentValues.SetValues(updated);
                    }

                    var accounts = await Subledger.ControlAccountsAsync(
                        database,
                        context.TenantId,
                        receipt.LegalEntityId,
                        [ControlRoles.Bank, ControlRoles.Ar],
                        ct);

                    var journalLines = new List<JournalLineInput>();

                    if (context.Fx is null)
                    {
                        journalLines.Add(Subledger.Debit(
                            accounts[ControlRoles.Bank],
                            receipt.Amount,
                            $"{receipt.Number} customer receipt"));
                        journalLines.Add(Subledger.Credit(
                            accounts[ControlRoles.Ar],
                            receipt.Amount,
                            $"{receipt.Number} customer receipt"));
                    }
                    else
                    {
                        var invoiceRates = await Subledger.LoadExchangeRatesAsync(
                            database,
                            context.TenantId,
                            invoices.Select(x => x.JournalEntryId),
                            ct);

                        var settlement = SettlementCalculator.ComputeFx(
                            receipt.Amount,
                            allocated,
                            allocations
                                .Select(x => (
                                    x.Amount,
                                    Subledger.InvoiceRate(
                                        byId[x.CustomerInvoiceId].JournalEntryId,
                                        invoiceRates)))
                                .ToList(),
                            context.Fx.Rate,
                            isReceivable: true);

                        journalLines.Add(Subledger.Debit(
                            accounts[ControlRoles.Bank],
                            settlement.SettlementBase,
                            $"{receipt.Number} customer receipt"));
                        journalLines.Add(Subledger.Credit(
                            accounts[ControlRoles.Ar],
                            settlement.ControlAmount,
                            $"{receipt.Number} customer receipt"));

                        if (settlement.FxDifference != 0m)
                        {
                            var fxAccount = await Subledger.FxGainLossAccountAsync(
                                database,
                                context.TenantId,
                                receipt.LegalEntityId,
                                ct);

                            journalLines.Add(SettlementCalculator.FxDifferenceLine(
                                fxAccount,
                                settlement.FxDifference,
                                receipt.Number));
                        }
                    }

                    var journal = await Subledger.PostAsync(
                        database,
                        numbering,
                        new SubledgerPosting(
                            context.TenantId,
                            receipt.LegalEntityId,
                            receipt.ValueDate,
                            receipt.Currency,
                            $"Customer receipt {receipt.Number}",
                            new JournalSource(
                                "Accounting",
                                SubledgerDocuments.CustomerReceipt,
                                receipt.Id,
                                SubledgerEvents.CustomerReceiptPosted),
                            journalLines,
                            context.IdempotencyKey,
                            context.UserId,
                            context.CorrelationId,
                            context.Now,
                            Fx: context.Fx is null ? null : context.Fx with { ConvertLines = false }),
                        ct);

                    var posted = receipt with
                    {
                        Status = SubledgerStatuses.Posted,
                        UnappliedAmount = unapplied,
                        JournalEntryId = journal.Entry.Id,
                        PostedAt = context.Now,
                        PostedByUserId = context.UserId,
                        Version = receipt.Version + 1
                    };

                    database.Entry(receipt).CurrentValues.SetValues(posted);

                    Subledger.Publish(
                        database,
                        context.TenantId,
                        "CustomerReceiptPosted",
                        eventId => new
                        {
                            eventId,
                            tenantId = context.TenantId,
                            legalEntityId = receipt.LegalEntityId,
                            receiptId = receipt.Id,
                            customerId = receipt.CustomerId,
                            documentNumber = receipt.Number,
                            receivedAmount = receipt.Amount,
                            unappliedAmount = unapplied,
                            currencyCode = receipt.Currency,
                            allocationCount = allocations.Count,
                            occurredAt = context.Now
                        },
                        context.Now,
                        context.CorrelationId);

                    return new SubledgerPostOutcome<CustomerReceiptView>(
                        journal.Entry,
                        posted.Version,
                        new
                        {
                            receipt.Number,
                            status = posted.Status,
                            posted.UnappliedAmount,
                            posted.JournalEntryId,
                            allocationCount = allocations.Count
                        },
                        await ViewAsync(database, posted, ct));
                }),
            cancellationToken);
}
