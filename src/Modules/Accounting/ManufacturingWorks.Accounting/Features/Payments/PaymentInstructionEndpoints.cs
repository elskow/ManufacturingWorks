using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal sealed record PaymentInstructionCreateRequest(
    string? Provider,
    string? Method,
    string? BankCode,
    string? BankAccountCode);

internal sealed record PaymentInstructionView(
    Guid Id,
    string DocumentNumber,
    string Reference,
    Guid CustomerInvoiceId,
    Guid CustomerId,
    Guid LegalEntityId,
    string Provider,
    string Environment,
    int CredentialVersion,
    string Method,
    string? BankCode,
    string BankAccountCode,
    string Currency,
    MoneyView Amount,
    string Status,
    string? RedirectUrl,
    string? VirtualAccountNumber,
    Guid? CustomerReceiptId,
    DateTimeOffset? PaidAt,
    DateTimeOffset CreatedAt,
    int Version);

internal static class PaymentInstructionEndpoints
{
    internal static async Task<IResult> Create(
        Guid customerInvoiceId,
        PaymentInstructionCreateRequest body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A payment instruction body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = Subledger.RequestFingerprint(new { customerInvoiceId, body });
        var replay = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.PaymentInstructionCreate,
            fingerprint,
            cancellationToken);

        if (replay is not null)
        {
            return await ReplayAsync(database, scopeAuthorizer, tenantId, replay.DocumentId, httpContext, cancellationToken);
        }

        var invoice = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == customerInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, invoice.LegalEntityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        if (!string.Equals(entity.CountryCode, "ID", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_JURISDICTION_UNSUPPORTED,
                "Online QRIS and virtual account payments are available only for Indonesian legal entities.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        if (!string.Equals(invoice.Currency, "IDR", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_CURRENCY_UNSUPPORTED,
                "Online QRIS and virtual account payments support IDR customer invoices only.",
                new Dictionary<string, string> { ["currency"] = invoice.Currency });
        }

        var amount = Amounts.RoundMoney(invoice.OpenAmount);

        if (amount <= 0m
            || invoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_INVOICE_NOT_PAYABLE,
                "Only a posted or partially paid invoice with an open balance can receive a payment instruction.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        if (amount != decimal.Truncate(amount))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_AMOUNT_UNSUPPORTED,
                "QRIS and virtual account payments require a whole-rupiah amount.",
                new Dictionary<string, string> { ["amount"] = amount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) });
        }

        var provider = registry.Require(body.Provider);
        var descriptor = provider.Descriptor;
        var method = PaymentMethods.Normalize(body.Method);
        var methodDescriptor = descriptor.FindMethod(method)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                $"{descriptor.Name} does not support the {method} payment method.",
                new Dictionary<string, string>
                {
                    ["method"] = $"Supported: {string.Join(", ", descriptor.Methods.Select(x => x.Code))}.",
                });
        var bankCode = method == PaymentMethods.VirtualAccount
            ? (body.BankCode ?? "").Trim().ToLowerInvariant()
            : null;

        if (method == PaymentMethods.VirtualAccount && bankCode!.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "A virtual account payment requires a bankCode.",
                new Dictionary<string, string> { ["bankCode"] = "Required for va." });
        }

        if (method == PaymentMethods.VirtualAccount
            && !methodDescriptor.Banks.Any(bank => string.Equals(bank.Code, bankCode, StringComparison.Ordinal)))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                $"{descriptor.Name} does not support the virtual account bank code.",
                new Dictionary<string, string>
                {
                    ["bankCode"] = $"Supported: {string.Join(", ", methodDescriptor.Banks.Select(x => x.Code))}.",
                });
        }

        if (method == PaymentMethods.Qris && !string.IsNullOrWhiteSpace(body.BankCode))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "A QRIS payment instruction does not accept a bankCode.",
                new Dictionary<string, string> { ["bankCode"] = "Omit for qris." });
        }

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var configured = await PaymentIntegrationStore.RequireActiveAsync(
            database,
            registry,
            protector,
            hostEnvironment,
            tenantId,
            invoice.LegalEntityId,
            descriptor.Code,
            cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"payment-instruction:{tenantId:N}:{idempotencyKey}";
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var existingReplay = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.PaymentInstructionCreate,
            fingerprint,
            cancellationToken);

        if (existingReplay is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return await ReplayAsync(database, scopeAuthorizer, tenantId, existingReplay.DocumentId, httpContext, cancellationToken);
        }

        var number = await Subledger.NumberAsync(database, numbering, "payment_instruction", invoice.LegalEntityId, cancellationToken);
        var reference = $"MW{Guid.NewGuid():N}";
        var charge = await configured.Adapter.CreateChargeAsync(
            new PaymentChargeRequest(
                configured.Setting.Environment,
                reference,
                amount,
                invoice.Currency,
                invoice.Number,
                method,
                bankCode),
            configured.Credentials,
            cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var instruction = new PaymentInstruction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = invoice.LegalEntityId,
            CustomerInvoiceId = invoice.Id,
            CustomerId = invoice.CustomerId,
            Number = number,
            Reference = reference,
            Provider = descriptor.Code,
            Environment = configured.Setting.Environment,
            Method = method,
            BankCode = bankCode,
            BankAccountCode = bankAccountCode,
            Currency = invoice.Currency,
            Amount = amount,
            Status = PaymentInstructionStatuses.Pending,
            ProviderToken = charge.ProviderReference,
            RedirectUrl = charge.RedirectUrl,
            CredentialVersion = configured.Setting.CredentialVersion,
            CallbackSecretProtected = protector.Protect(configured.CallbackSecret),
            CreatedAt = now,
            UpdatedAt = now,
            Version = 1,
        };

        database.PaymentInstructions.Add(instruction);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.PaymentInstructionCreate,
            fingerprint,
            instruction.Id,
            now);
        var eventId = Guid.NewGuid();
        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PaymentInstructionCreated",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = instruction.LegalEntityId,
                    paymentInstructionId = instruction.Id,
                    documentNumber = instruction.Number,
                    reference = instruction.Reference,
                    customerInvoiceId = instruction.CustomerInvoiceId,
                    customerId = instruction.CustomerId,
                    provider = instruction.Provider,
                    method = instruction.Method,
                    currencyCode = instruction.Currency,
                    amount = instruction.Amount,
                    status = instruction.Status,
                    occurredAt = now,
                },
                now,
                httpContext.TraceIdentifier));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            var concurrent = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.PaymentInstructionCreate,
                fingerprint,
                cancellationToken);

            if (concurrent is not null)
            {
                return await ReplayAsync(database, scopeAuthorizer, tenantId, concurrent.DocumentId, httpContext, cancellationToken);
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The payment instruction was created concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.payment_instruction.created",
                nameof(PaymentInstruction),
                instruction.Id,
                instruction.LegalEntityId,
                null,
                View(instruction),
                tenantId,
                session.UserId),
            cancellationToken);

        httpContext.SetVersionHeader(instruction.Version);
        return Results.Created(
            $"/api/v1/payment-instructions/{instruction.Id}",
            View(instruction));
    }

    internal static async Task<IResult> Get(
        Guid paymentInstructionId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var instruction = await database.PaymentInstructions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == paymentInstructionId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND, "No payment instruction matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, instruction.LegalEntityId, cancellationToken);
        httpContext.SetVersionHeader(instruction.Version);
        return Results.Ok(View(instruction));
    }

    internal static async Task<IResult> List(
        Guid? legalEntityId,
        Guid? customerInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required for payment instructions.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var session = principal.Session();
        await scopeAuthorizer.Demand(AccountingPermissions.Read, entityId, cancellationToken);
        var limit = request.Limit();
        var cursor = AccountingRequest.JournalCursorValue(request);
        var query = database.PaymentInstructions
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId && x.LegalEntityId == entityId);

        if (customerInvoiceId is { } invoiceId && invoiceId != Guid.Empty)
        {
            query = query.Where(x => x.CustomerInvoiceId == invoiceId);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.CreatedAt > after.CreatedAt
                || (x.CreatedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        return Results.Ok(new PageView<PaymentInstructionView>(rows.Select(View).ToList(), page));
    }

    internal static async Task<IResult> ReplayAsync(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        Guid instructionId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var instruction = await database.PaymentInstructions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == instructionId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND, "The payment instruction no longer exists.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, instruction.LegalEntityId, cancellationToken);
        httpContext.SetVersionHeader(instruction.Version);
        return Results.Ok(View(instruction));
    }

    internal static PaymentInstructionView View(PaymentInstruction instruction) => new(
        instruction.Id,
        instruction.Number,
        instruction.Reference,
        instruction.CustomerInvoiceId,
        instruction.CustomerId,
        instruction.LegalEntityId,
        instruction.Provider,
        instruction.Environment,
        instruction.CredentialVersion,
        instruction.Method,
        instruction.BankCode,
        instruction.BankAccountCode,
        instruction.Currency,
        Format.Money(instruction.Amount, instruction.Currency),
        instruction.Status,
        instruction.RedirectUrl,
        instruction.Provider == PaymentProviders.Bca && !string.IsNullOrWhiteSpace(instruction.ProviderToken)
            ? instruction.ProviderToken.Trim()
            : null,
        instruction.CustomerReceiptId,
        instruction.PaidAt,
        instruction.CreatedAt,
        instruction.Version);
}
