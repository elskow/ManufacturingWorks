using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record PaymentCallbackAckView(string Status, Guid? PaymentInstructionId, Guid? CustomerReceiptId);

internal static class PaymentCallbackEndpoint
{
    internal static async Task<IResult> MidtransNotification(
        JsonElement body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        PaymentSecretProtector protector,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw CallbackInvalid("A payment notification JSON object is required.", "body");
        }

        var orderId = RequiredString(body, "order_id", 64);
        var statusCode = RequiredString(body, "status_code", 16);
        var grossRaw = RequiredScalar(body, "gross_amount", 64);
        var signature = RequiredString(body, "signature_key", 512);
        var transactionStatus = RequiredString(body, "transaction_status", 32).ToLowerInvariant();
        var fraudStatus = OptionalString(body, "fraud_status");
        var providerTransactionId = OptionalString(body, "transaction_id");
        var transactionId = providerTransactionId is { Length: > 128 } ? providerTransactionId[..128] : providerTransactionId;

        if (!decimal.TryParse(grossRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out var grossAmount))
        {
            throw CallbackInvalid("gross_amount is not a decimal amount.", "gross_amount");
        }

        var intent = await database.PaymentInstructions
            .FirstOrDefaultAsync(x => x.Reference == orderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND, "No payment instruction matches the payment notification.");

        var setting = await database.PaymentProviderSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == intent.TenantId
                    && x.LegalEntityId == intent.LegalEntityId
                    && x.Provider == intent.Provider,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "The payment provider credential is not configured for this payment instruction.");

        var serverKey = protector.Unprotect(setting.ServerKeyProtected);
        var expected = Convert.ToHexString(
            SHA512.HashData(Encoding.UTF8.GetBytes(orderId + statusCode + grossRaw + serverKey)))
            .ToLowerInvariant();
        var actual = signature.ToLowerInvariant();
        var expectedBytes = Encoding.ASCII.GetBytes(expected);
        var actualBytes = Encoding.ASCII.GetBytes(actual);

        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_SIGNATURE_INVALID,
                "The payment notification signature is invalid.");
        }

        if (Amounts.RoundMoney(grossAmount) != Amounts.RoundMoney(intent.Amount))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_AMOUNT_MISMATCH,
                "The payment notification amount does not match the payment instruction.",
                new Dictionary<string, string>
                {
                    ["gross_amount"] = grossAmount.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["expected"] = intent.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                });
        }

        var paid = statusCode == "200"
            && transactionStatus is "settlement" or "capture"
            && (fraudStatus is null || string.Equals(fraudStatus, "accept", StringComparison.OrdinalIgnoreCase));

        var targetStatus = transactionStatus switch
        {
            "settlement" or "capture" => paid ? PaymentInstructionStatuses.Paid : PaymentInstructionStatuses.Pending,
            "pending" => PaymentInstructionStatuses.Pending,
            "deny" or "failure" => PaymentInstructionStatuses.Failed,
            "cancel" => PaymentInstructionStatuses.Cancelled,
            "expire" => PaymentInstructionStatuses.Expired,
            _ => null,
        };

        if (targetStatus is null)
        {
            return Ack(intent.Id, intent.CustomerReceiptId);
        }

        if (intent.Status == PaymentInstructionStatuses.Paid)
        {
            return Ack(intent.Id, intent.CustomerReceiptId);
        }

        if (targetStatus == PaymentInstructionStatuses.Paid)
        {
            var paidAt = ParsePaidAt(OptionalString(body, "settlement_time") ?? OptionalString(body, "transaction_time"));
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
                httpContext.User = CallbackPrincipal(intent.TenantId, intent.LegalEntityId);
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
                ProviderTransactionId = transactionId,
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
                        provider = intent.Provider,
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
                    "midtrans"),
                cancellationToken);

            return Ack(intent.Id, receipt.Id);
        }

        if (intent.Status == targetStatus || intent.Status != PaymentInstructionStatuses.Pending)
        {
            return Ack(intent.Id, intent.CustomerReceiptId);
        }

        var updatedStatus = intent with
        {
            Status = targetStatus,
            ProviderTransactionId = transactionId ?? intent.ProviderTransactionId,
            FailureReason = targetStatus == PaymentInstructionStatuses.Pending
                ? null
                : $"{transactionStatus}:{statusCode}",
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
                "midtrans"),
            cancellationToken);

        return Ack(intent.Id, intent.CustomerReceiptId);
    }

    private static ClaimsPrincipal CallbackPrincipal(Guid tenantId, Guid legalEntityId)
    {
        var claims = new List<Claim>
        {
            new(SessionClaims.UserId, Guid.Empty.ToString()),
            new(SessionClaims.TenantId, tenantId.ToString()),
            new(SessionClaims.ServiceAccountId, Guid.Empty.ToString()),
            new(SessionClaims.AllowedLegalEntityId, legalEntityId.ToString()),
            new(SessionClaims.Actor, "midtrans"),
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

    private static IResult Ack(Guid paymentInstructionId, Guid? customerReceiptId) =>
        Results.Ok(new PaymentCallbackAckView("ok", paymentInstructionId, customerReceiptId));

    private static DateTimeOffset ParsePaidAt(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw)
            && DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed;
        }

        return DateTimeOffset.UtcNow;
    }

    private static string RequiredString(JsonElement body, string name, int maxLength)
    {
        var value = OptionalString(body, name);

        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw CallbackInvalid($"{name} is required and must be at most {maxLength} characters.", name);
        }

        return value;
    }

    private static string RequiredScalar(JsonElement body, string name, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element))
        {
            throw CallbackInvalid($"{name} is required.", name);
        }

        var value = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.Number => element.GetRawText(),
            _ => "",
        };

        if (value.Length == 0 || value.Length > maxLength)
        {
            throw CallbackInvalid($"{name} is invalid.", name);
        }

        return value;
    }

    private static string? OptionalString(JsonElement body, string name) =>
        body.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()?.Trim()
            : null;

    private static Rejection CallbackInvalid(string message, string field) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID,
            message,
            new Dictionary<string, string> { [field] = "Invalid." });
}
