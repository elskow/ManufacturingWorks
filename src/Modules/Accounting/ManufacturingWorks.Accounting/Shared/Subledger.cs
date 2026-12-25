using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ManufacturingWorks.Accounting;

internal static class SubledgerStatuses
{
    internal const string Draft = "draft";
    internal const string Posted = "posted";
    internal const string PartiallyPaid = "partially_paid";
    internal const string Paid = "paid";
    internal const string Open = "open";
    internal const string Closed = "closed";

    internal static readonly IReadOnlySet<string> Invoice = new HashSet<string>(StringComparer.Ordinal)
    {
        Draft,
        Posted,
        PartiallyPaid,
        Paid
    };

    internal static readonly IReadOnlySet<string> BankStatement = new HashSet<string>(StringComparer.Ordinal)
    {
        Open,
        Closed
    };
}

internal static class BankDirections
{
    internal const string In = "in";
    internal const string Out = "out";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        In,
        Out
    };

    internal static bool IsIn(string direction) => string.Equals(direction, In, StringComparison.Ordinal);
}

internal static class MatchedDocumentTypes
{
    internal const string SupplierPayment = "supplier_payment";
    internal const string CustomerReceipt = "customer_receipt";
}

internal static class SubledgerOperations
{
    internal const string SupplierInvoiceCreate = "supplier_invoice.create";
    internal const string SupplierNoteCreate = "supplier_note.create";
    internal const string CustomerInvoiceCreate = "customer_invoice.create";
    internal const string CustomerInvoiceRequest = "customer_invoice.request";
    internal const string CustomerCreditNoteCreate = "customer_credit_note.create";
    internal const string SupplierPaymentCreate = "supplier_payment.create";
    internal const string CustomerReceiptCreate = "customer_receipt.create";
    internal const string TaxInvoiceIssue = "tax_invoice.issue";
    internal const string TaxInvoiceReplace = "tax_invoice.replace";
    internal const string TaxInvoiceCoretaxSubmission = "tax_invoice.coretax_submission";
    internal const string PaymentInstructionCreate = "payment_instruction.create";
}

internal static class SubledgerDocuments
{
    internal const string SupplierInvoice = "supplier_invoice";
    internal const string SupplierCreditNote = "supplier_credit_note";
    internal const string SupplierDebitNote = "supplier_debit_note";
    internal const string CustomerInvoice = "customer_invoice";
    internal const string CustomerCreditNote = "customer_credit_note";
    internal const string SupplierPayment = "supplier_payment";
    internal const string CustomerReceipt = "customer_receipt";
    internal const string PurchaseReturn = "purchase_return";
    internal const string TaxInvoice = "tax_invoice";
}

internal static class SubledgerEvents
{
    internal const string SupplierInvoicePosted = "supplier_invoice_posted";
    internal const string SupplierCreditNotePosted = "supplier_credit_note_posted";
    internal const string SupplierDebitNotePosted = "supplier_debit_note_posted";
    internal const string CustomerInvoicePosted = "customer_invoice_posted";
    internal const string CustomerCreditNotePosted = "customer_credit_note_posted";
    internal const string SupplierPaymentPosted = "supplier_payment_posted";
    internal const string CustomerReceiptPosted = "customer_receipt_posted";
    internal const string PurchaseReturnCredited = "purchase_return_credited";
}

internal sealed record SubledgerPosting(
    Guid TenantId,
    Guid LegalEntityId,
    DateOnly EntryDate,
    string Currency,
    string Description,
    JournalSource Source,
    IReadOnlyList<JournalLineInput> Lines,
    string IdempotencyKey,
    Guid UserId,
    string CorrelationId,
    DateTimeOffset Now,
    FxConversion? Fx = null);

internal static class Subledger
{
    internal static Task<JournalEntry?> FindJournalAsync(
        AccountingDbContext database,
        Guid tenantId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

    internal static void EnsureJournalSource(JournalEntry journal, Guid sourceId, params string[] sourceTypes)
    {
        if (!sourceTypes.Contains(journal.SourceType, StringComparer.Ordinal) || journal.SourceId != sourceId)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another source document.",
                "Idempotency-Key",
                "Already used.");
        }
    }

    internal static void Publish(
        AccountingDbContext database,
        Guid tenantId,
        string eventType,
        Func<Guid, object> payload,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(tenantId, eventId, eventType, payload(eventId), now, correlationId));
    }

    internal static async Task SaveAndCommitAsync(
        AccountingDbContext database,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async Task CommitAsync(
        AccountingDbContext database,
        IDbContextTransaction transaction,
        string concurrencyMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await SaveAndCommitAsync(database, transaction, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, concurrencyMessage);
        }
    }

    internal static (decimal Net, decimal Tax, decimal Gross) RoundTotals(decimal net, decimal tax)
    {
        var netTotal = Amounts.RoundMoney(net);
        var taxTotal = Amounts.RoundMoney(tax);
        return (netTotal, taxTotal, Amounts.RoundMoney(netTotal + taxTotal));
    }

    internal static async Task<LegalEntitySnapshot> RequireActiveEntityAsync(
        ILegalEntityDirectory legalEntities,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.Get(legalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        return entity;
    }

    internal static async Task<LegalEntitySnapshot> RequireActiveEntityForTenantAsync(
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        return entity;
    }

    internal static async Task<JournalPosting> PostAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        SubledgerPosting posting,
        CancellationToken cancellationToken) =>
        await JournalWriter.CreateAsync(
            database,
            numbering,
            posting.TenantId,
            posting.LegalEntityId,
            posting.EntryDate,
            posting.Currency,
            posting.Description,
            posting.Source,
            posting.Lines,
            posting.IdempotencyKey,
            posting.UserId,
            posting.CorrelationId,
            posting.Now,
            cancellationToken,
            posting.Fx);

    internal static async Task<FxConversion?> ResolveFxAsync(
        IExchangeRateReader fxRates,
        Guid tenantId,
        string documentCurrency,
        string baseCurrency,
        DateOnly onDate,
        CancellationToken cancellationToken)
    {
        if (string.Equals(documentCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rate = await fxRates.GetRateAsync(tenantId, documentCurrency, baseCurrency, onDate, cancellationToken);

        if (rate is null)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"No {documentCurrency}->{baseCurrency} exchange rate is effective on or before {onDate:yyyy-MM-dd}.",
                "currency",
                $"An exchange rate {documentCurrency}->{baseCurrency} effective on or before the posting date.");
        }

        return new FxConversion(documentCurrency, baseCurrency, rate.Value, ConvertLines: true);
    }

    internal static async Task<Dictionary<Guid, decimal>> LoadExchangeRatesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IEnumerable<Guid?> journalEntryIds,
        CancellationToken cancellationToken)
    {
        var ids = journalEntryIds
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Distinct()
            .ToArray();

        return ids.Length == 0
            ? new Dictionary<Guid, decimal>()
            : await database.JournalEntries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.ExchangeRate, cancellationToken);
    }

    internal static decimal InvoiceRate(
        Guid? journalEntryId,
        IReadOnlyDictionary<Guid, decimal> rates) =>
        journalEntryId is { } id && rates.TryGetValue(id, out var rate) && rate > 0m
            ? rate
            : 1m;

    internal static async Task<Account> FxGainLossAccountAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var account = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.IsActive
                && x.ControlKind != null
                && x.ControlKind.ToLower() == ControlRoles.FxGainLoss)
            .OrderBy(x => x.Code)
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING,
                "No active FX_GAIN_LOSS account is configured in the chart of accounts.",
                "controlRole",
                ControlRoles.Describe(ControlRoles.FxGainLoss));
        }

        return account;
    }

    internal static async Task<Dictionary<string, Account>> ControlAccountsAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken)
    {
        var normalized = roles
            .Select(role => role.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var accounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.IsActive
                && x.IsControl
                && x.ControlKind != null
                && normalized.Contains(x.ControlKind.ToLower()))
            .ToListAsync(cancellationToken);

        var byRole = new Dictionary<string, Account>(StringComparer.Ordinal);

        foreach (var account in accounts.OrderBy(x => x.Code, StringComparer.Ordinal))
        {
            if (account.ControlKind is { } kind)
            {
                byRole.TryAdd(kind.ToLowerInvariant(), account);
            }
        }

        foreach (var role in normalized)
        {
            if (!byRole.ContainsKey(role))
            {
                var described = ControlRoles.Describe(role);

                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING,
                    $"No active {described} control account is configured in the tenant chart of accounts.",
                    "controlRole",
                    described);
            }
        }

        return byRole;
    }

    internal static async Task<Dictionary<string, TaxCode>> TaxCodesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<string?> codes,
        string kind,
        CancellationToken cancellationToken)
    {
        var requested = codes.ToList();

        if (requested.Count == 0 || requested.Any(string.IsNullOrWhiteSpace))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_TAX_CODE_MISSING,
                "A tax code is required on every invoice line.",
                "taxCode",
                "Required.");
        }

        var normalized = requested
            .Select(code => code!.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var found = await database.TaxCodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.IsActive
                && normalized.Contains(x.Code))
            .ToListAsync(cancellationToken);

        var byCode = found.ToDictionary(x => x.Code, StringComparer.Ordinal);

        foreach (var code in normalized)
        {
            if (!byCode.TryGetValue(code, out var taxCode))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_NOT_FOUND,
                    $"No active tax code {code} is configured for the legal entity.",
                    "taxCode",
                    code);
            }

            if (!string.Equals(taxCode.Kind, kind, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_INVALID,
                    $"Tax code {code} is not a {kind} tax code.",
                    "taxCode",
                    code);
            }
        }

        return byCode;
    }

    internal static JournalLineInput Debit(Account account, decimal amount, string? description) =>
        new(account.Id, amount, 0m, description);

    internal static JournalLineInput Credit(Account account, decimal amount, string? description) =>
        new(account.Id, 0m, amount, description);

    internal static Task AuditJournalAsync(
        IAuditTrail auditTrail,
        JournalEntry entry,
        CancellationToken cancellationToken) =>
        auditTrail.Append(
            new AuditEntry(
                "accounting.journal.post",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                null,
                new
                {
                    entry.Number,
                    entry.EntryDate,
                    entry.Currency,
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    entry.EventType
                }),
            cancellationToken);

    internal static async Task<string> NumberAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        string documentType,
        Guid legalEntityId,
        CancellationToken cancellationToken) =>
        (await FinancialNumbering.AllocateAsync(
            database,
            numbering,
            new DocumentNumberRequest("Accounting", documentType, legalEntityId),
            cancellationToken)).Value;

    internal static string InvoiceStatus(decimal grossAmount, decimal openAmount) =>
        openAmount <= 0m
            ? SubledgerStatuses.Paid
            : openAmount < grossAmount
                ? SubledgerStatuses.PartiallyPaid
                : SubledgerStatuses.Posted;

    private static readonly JsonSerializerOptions FingerprintOptions = new(JsonSerializerDefaults.Web);

    internal static string RequestFingerprint(object payload) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, FingerprintOptions))))
            .ToLowerInvariant();

    internal static async Task<IdempotencyKey?> FindIdempotencyAsync(
        AccountingDbContext database,
        Guid tenantId,
        string idempotencyKey,
        string operation,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var existing = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Key == idempotencyKey,
                cancellationToken);

        if (existing is null)
        {
            return null;
        }

        var storedFingerprint = existing.RequestFingerprint ?? "";

        if (!string.Equals(existing.Operation, operation, StringComparison.Ordinal)
            || (storedFingerprint.Length > 0
                && !string.Equals(storedFingerprint, fingerprint, StringComparison.Ordinal)))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key was already used with a different operation or request payload.",
                "Idempotency-Key",
                "Already used.");
        }

        return existing;
    }

    internal static void AddIdempotencyKey(
        AccountingDbContext database,
        Guid tenantId,
        string idempotencyKey,
        string operation,
        string fingerprint,
        Guid documentId,
        DateTimeOffset now) =>
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Key = idempotencyKey,
            Operation = operation,
            RequestFingerprint = fingerprint,
            DocumentId = documentId,
            CreatedAt = now
        });

    internal static Task<List<SupplierInvoice>> LockSupplierInvoicesAsync(AccountingDbContext database, Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
        invoiceIds.Count == 0
            ? Task.FromResult(new List<SupplierInvoice>())
            : database.SupplierInvoices.FromSqlInterpolated($"SELECT * FROM accounting.supplier_invoices WHERE tenant_id = {tenantId} AND id = ANY({invoiceIds.ToArray()}) FOR UPDATE").AsTracking().ToListAsync(cancellationToken);

    internal static Task<List<CustomerInvoice>> LockCustomerInvoicesAsync(AccountingDbContext database, Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
        invoiceIds.Count == 0
            ? Task.FromResult(new List<CustomerInvoice>())
            : database.CustomerInvoices.FromSqlInterpolated($"SELECT * FROM accounting.customer_invoices WHERE tenant_id = {tenantId} AND id = ANY({invoiceIds.ToArray()}) FOR UPDATE").AsTracking().ToListAsync(cancellationToken);

    internal static Task<SupplierInvoice?> LockSupplierInvoiceAsync(AccountingDbContext database, Guid tenantId, Guid invoiceId, CancellationToken cancellationToken) =>
        database.SupplierInvoices.FromSqlInterpolated($"SELECT * FROM accounting.supplier_invoices WHERE tenant_id = {tenantId} AND id = {invoiceId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static Task<SupplierNote?> LockSupplierNoteAsync(AccountingDbContext database, Guid tenantId, Guid noteId, CancellationToken cancellationToken) =>
        database.SupplierNotes.FromSqlInterpolated($"SELECT * FROM accounting.supplier_notes WHERE tenant_id = {tenantId} AND id = {noteId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static Task<CustomerInvoice?> LockCustomerInvoiceAsync(AccountingDbContext database, Guid tenantId, Guid invoiceId, CancellationToken cancellationToken) =>
        database.CustomerInvoices.FromSqlInterpolated($"SELECT * FROM accounting.customer_invoices WHERE tenant_id = {tenantId} AND id = {invoiceId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static Task<SupplierPayment?> LockSupplierPaymentAsync(AccountingDbContext database, Guid tenantId, Guid paymentId, CancellationToken cancellationToken) =>
        database.SupplierPayments.FromSqlInterpolated($"SELECT * FROM accounting.supplier_payments WHERE tenant_id = {tenantId} AND id = {paymentId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static Task<CustomerReceipt?> LockCustomerReceiptAsync(AccountingDbContext database, Guid tenantId, Guid receiptId, CancellationToken cancellationToken) =>
        database.CustomerReceipts.FromSqlInterpolated($"SELECT * FROM accounting.customer_receipts WHERE tenant_id = {tenantId} AND id = {receiptId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static Task<TaxInvoice?> LockTaxInvoiceAsync(AccountingDbContext database, Guid tenantId, Guid taxInvoiceId, CancellationToken cancellationToken) =>
        database.TaxInvoices.FromSqlInterpolated($"SELECT * FROM accounting.tax_invoices WHERE tenant_id = {tenantId} AND id = {taxInvoiceId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static Task<BankStatement?> LockBankStatementAsync(AccountingDbContext database, Guid tenantId, Guid statementId, CancellationToken cancellationToken) =>
        database.BankStatements.FromSqlInterpolated($"SELECT * FROM accounting.bank_statements WHERE tenant_id = {tenantId} AND id = {statementId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken);

    internal static void EnsureDate(DateOnly date, string field)
    {
        if (date == default)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, $"{field} is required.", field, "Required.");
        }
    }

    internal static void EnsureAmountCurrency(MoneyPayload? payload, string currency, string field)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.Currency))
        {
            return;
        }

        AccountingFormat.EnsureBaseCurrency(AccountingFormat.ParseCurrency(payload, field), currency);
    }

    internal static string RequiredText(string? value, string field, int maxLength)
    {
        var text = (value ?? "").Trim();

        if (text.Length is 0 || text.Length > maxLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is required and may not exceed {maxLength} characters.",
                field,
                $"Required, at most {maxLength} characters.");
        }

        return text;
    }
}
