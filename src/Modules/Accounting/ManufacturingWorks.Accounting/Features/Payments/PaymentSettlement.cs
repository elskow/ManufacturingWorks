using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class PaymentSettlement
{
    internal static async Task<PaymentCallbackAckView> ApplyAsync(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        HttpContext httpContext,
        PaymentInstruction intent,
        PaymentCallbackEvent callback,
        string providerCode,
        CancellationToken cancellationToken)
    {
        if (callback.Status is null || intent.Status == PaymentInstructionStatuses.Paid)
        {
            return Ack(intent.Id, intent.CustomerReceiptId);
        }

        if (callback.Status == PaymentInstructionStatuses.Paid)
        {
            var paidAt = callback.PaidAt ?? DateTimeOffset.UtcNow;
            var invoice = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == intent.TenantId && x.Id == intent.CustomerInvoiceId,
                    cancellationToken);

            if (invoice is null
                || invoice.LegalEntityId != intent.LegalEntityId
                || invoice.CustomerId != intent.CustomerId
                || !string.Equals(invoice.Currency, intent.Currency, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_STATE_INVALID,
                    "The payment instruction no longer matches its customer invoice.");
            }

            var entity = await legalEntities.GetForTenant(intent.TenantId, intent.LegalEntityId, cancellationToken);

            if (!entity.IsActive)
            {
                throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
            }

            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(entity.TimeZone, out var foundZone)
                ? foundZone
                : TimeZoneInfo.Utc;
            var valueDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(paidAt, zone).DateTime);
            var allocationAmount = invoice.OpenAmount > 0m
                && invoice.Status is SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid
                    ? Amounts.RoundMoney(Math.Min(intent.Amount, invoice.OpenAmount))
                    : 0m;
            var allocations = allocationAmount > 0m
                ? new List<CustomerReceiptAllocationRequest>
                {
                    new(
                        invoice.Id,
                        new MoneyPayload(
                            allocationAmount.ToString("0.0000", CultureInfo.InvariantCulture),
                            intent.Currency)),
                }
                : [];

            var originalUser = httpContext.User;
            var originalIdempotency = httpContext.Request.Headers["Idempotency-Key"].ToString();
            var originalIfMatch = httpContext.Request.Headers.IfMatch.ToString();
            CustomerReceiptView receipt;

            try
            {
                httpContext.User = CallbackPrincipal(providerCode, intent.TenantId, intent.LegalEntityId);
                var createKey = $"payment:{intent.Id:N}:receipt";
                httpContext.Request.Headers["Idempotency-Key"] = createKey;
                var createResult = await CustomerReceiptsEndpoints.Create(
                    database,
                    scopeAuthorizer,
                    legalEntities,
                    partners,
                    numbering,
                    auditTrail,
                    httpContext.User,
                    httpContext.Request,
                    httpContext,
                    new CustomerReceiptCreateRequest(
                        intent.CustomerId,
                        intent.LegalEntityId,
                        intent.BankAccountCode,
                        valueDate,
                        intent.Currency,
                        new MoneyPayload(
                            intent.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                            intent.Currency),
                        allocations),
                    cancellationToken);
                var created = ResultValue<CustomerReceiptView>(createResult);
                httpContext.Request.Headers["Idempotency-Key"] = createKey + ":post";
                httpContext.Request.Headers.IfMatch = $"\"{created.Version}\"";
                var postResult = await CustomerReceiptsEndpoints.Post(
                    created.Id,
                    database,
                    scopeAuthorizer,
                    legalEntities,
                    fxRates,
                    numbering,
                    auditTrail,
                    httpContextAccessor,
                    httpContext.User,
                    httpContext.Request,
                    httpContext,
                    cancellationToken);
                receipt = ResultValue<CustomerReceiptView>(postResult);
            }
            finally
            {
                httpContext.User = originalUser;

                if (originalIdempotency.Length == 0)
                {
                    httpContext.Request.Headers.Remove("Idempotency-Key");
                }
                else
                {
                    httpContext.Request.Headers["Idempotency-Key"] = originalIdempotency;
                }

                if (originalIfMatch.Length == 0)
                {
                    httpContext.Request.Headers.Remove("If-Match");
                }
                else
                {
                    httpContext.Request.Headers.IfMatch = originalIfMatch;
                }
            }

            var now = DateTimeOffset.UtcNow;
            var updated = intent with
            {
                Status = PaymentInstructionStatuses.Paid,
                CustomerReceiptId = receipt.Id,
                ProviderTransactionId = callback.TransactionId ?? intent.ProviderTransactionId,
                PaidAt = paidAt,
                FailureReason = null,
                UpdatedAt = now,
                Version = intent.Version + 1,
            };
            database.Entry(intent).CurrentValues.SetValues(updated);
            var eventId = Guid.NewGuid();
            Outbox.Add(
                database,
                Outbox.Create(
                    intent.TenantId,
                    eventId,
                    "PaymentInstructionPaid",
                    new
                    {
                        eventId,
                        tenantId = intent.TenantId,
                        legalEntityId = intent.LegalEntityId,
                        paymentInstructionId = intent.Id,
                        documentNumber = intent.Number,
                        reference = intent.Reference,
                        customerInvoiceId = intent.CustomerInvoiceId,
                        customerId = intent.CustomerId,
                        customerReceiptId = receipt.Id,
                        receiptNumber = receipt.DocumentNumber,
                        provider = providerCode,
                        method = intent.Method,
                        currencyCode = intent.Currency,
                        amount = intent.Amount,
                        paidAt,
                        occurredAt = now,
                    },
                    now,
                    httpContext.TraceIdentifier));

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                var current = await database.PaymentInstructions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == intent.Id, cancellationToken);

                if (current?.Status == PaymentInstructionStatuses.Paid)
                {
                    return Ack(current.Id, current.CustomerReceiptId);
                }

                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_STATE_INVALID,
                    "The payment instruction changed while the notification was processed.");
            }

            await auditTrail.Append(
                new AuditEntry(
                    "accounting.payment_instruction.paid",
                    nameof(PaymentInstruction),
                    intent.Id,
                    intent.LegalEntityId,
                    PaymentInstructionEndpoints.View(intent),
                    PaymentInstructionEndpoints.View(updated),
                    intent.TenantId,
                    null,
                    providerCode),
                cancellationToken);

            return Ack(intent.Id, receipt.Id);
        }

        if (intent.Status == callback.Status || intent.Status != PaymentInstructionStatuses.Pending)
        {
            return Ack(intent.Id, intent.CustomerReceiptId);
        }

        var updatedStatus = intent with
        {
            Status = callback.Status,
            ProviderTransactionId = callback.TransactionId ?? intent.ProviderTransactionId,
            FailureReason = callback.Status == PaymentInstructionStatuses.Pending
                ? null
                : callback.FailureReason ?? callback.Status,
            UpdatedAt = DateTimeOffset.UtcNow,
            Version = intent.Version + 1,
        };
        database.Entry(intent).CurrentValues.SetValues(updatedStatus);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Ack(intent.Id, intent.CustomerReceiptId);
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.payment_instruction.updated",
                nameof(PaymentInstruction),
                intent.Id,
                intent.LegalEntityId,
                PaymentInstructionEndpoints.View(intent),
                PaymentInstructionEndpoints.View(updatedStatus),
                intent.TenantId,
                null,
                providerCode),
            cancellationToken);

        return Ack(intent.Id, intent.CustomerReceiptId);
    }

    private static ClaimsPrincipal CallbackPrincipal(string provider, Guid tenantId, Guid legalEntityId)
    {
        var claims = new List<Claim>
        {
            new(SessionClaims.UserId, Guid.Empty.ToString()),
            new(SessionClaims.TenantId, tenantId.ToString()),
            new(SessionClaims.ServiceAccountId, Guid.Empty.ToString()),
            new(SessionClaims.AllowedLegalEntityId, legalEntityId.ToString()),
            new(SessionClaims.Actor, provider),
            new(SessionClaims.Permission, AccountingPermissions.SubledgerManage),
            new(SessionClaims.Permission, AccountingPermissions.LedgerPost),
        };

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "payment-callback"));
    }

    private static T ResultValue<T>(IResult result) =>
        result is IValueHttpResult { Value: T value }
            ? value
            : throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The customer receipt operation did not return a receipt view.");

    private static PaymentCallbackAckView Ack(Guid paymentInstructionId, Guid? customerReceiptId) =>
        new("ok", paymentInstructionId, customerReceiptId);
}
