using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal sealed class BcaSnapTokenService(IDataProtectionProvider provider)
{
    internal const string ExpiresIn = "900";

    private const int TtlSeconds = 900;
    private readonly IDataProtector _protector = provider.CreateProtector("ManufacturingWorks.Accounting.BcaSnap.Token.v1");

    internal string Issue(string clientId)
    {
        var payload = $"{clientId}\n{DateTimeOffset.UtcNow.AddSeconds(TtlSeconds).ToUnixTimeSeconds()}";
        return WebEncoders.Base64UrlEncode(_protector.Protect(Encoding.UTF8.GetBytes(payload)));
    }

    internal string? Validate(string token)
    {
        try
        {
            var payload = Encoding.UTF8.GetString(_protector.Unprotect(WebEncoders.Base64UrlDecode(token)));
            var separator = payload.IndexOf('\n');
            return separator > 0
                && long.TryParse(
                    payload[(separator + 1)..],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var expiresAt)
                && expiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    ? payload[..separator]
                    : null;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}

internal sealed record BcaTokenResponseView(
    string ResponseCode, string ResponseMessage, string AccessToken, string TokenType, string ExpiresIn);

internal sealed record BcaLocalizedTextView(string English, string Indonesia);

internal sealed record BcaAmountView(string Value, string Currency);

internal sealed record BcaBillDetailView(
    string BillNo, BcaLocalizedTextView BillDescription, string BillSubCompany, BcaAmountView BillAmount,
    IReadOnlyDictionary<string, string> AdditionalInfo);

internal sealed record BcaFreeTextView(string English, string Indonesia);

internal sealed record BcaInquiryDataView(
    string InquiryStatus, BcaLocalizedTextView InquiryReason, string PartnerServiceId, string CustomerNo,
    string VirtualAccountNo, string VirtualAccountName, string VirtualAccountTrxType, string InquiryRequestId,
    BcaAmountView TotalAmount, string SubCompany, IReadOnlyList<BcaBillDetailView> BillDetails,
    IReadOnlyList<BcaFreeTextView> FreeTexts);

internal sealed record BcaInquiryResponseView(
    string ResponseCode, string ResponseMessage, BcaInquiryDataView VirtualAccountData);

internal sealed record BcaPaymentDataView(
    string PaymentFlagStatus, BcaLocalizedTextView PaymentFlagReason, string PartnerServiceId, string CustomerNo,
    string VirtualAccountNo, string VirtualAccountName, string PaymentRequestId, BcaAmountView PaidAmount,
    BcaAmountView TotalAmount, string TrxDateTime, string ReferenceNo);

internal sealed record BcaPaymentResponseView(
    string ResponseCode, string ResponseMessage, BcaPaymentDataView VirtualAccountData);

internal sealed class BcaSnapException(string responseCode, string responseMessage, int status) : Exception(responseMessage)
{
    internal string ResponseCode { get; } = responseCode;
    internal string ResponseMessage { get; } = responseMessage;
    internal int Status { get; } = status;
}

internal sealed record BcaCredentialCandidate(PaymentProviderSetting Setting, IReadOnlyDictionary<string, string> Credentials);

internal sealed record BcaSnapCall(
    PaymentInstruction Instruction, IReadOnlyDictionary<string, string> Credentials,
    string PartnerServiceId, string CustomerNo, string VirtualAccountNo);

internal sealed record BcaParsedAmount(decimal Amount, string Currency);

internal static class BcaSnapEndpoints
{
    private const double MaxTimestampSkewSeconds = 300d;

    internal static Task<IResult> AccessToken(
        AccountingDbContext database,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            httpContext,
            "73",
            async (_, body) =>
            {
                var clientKey = MandatoryHeader(httpContext.Request, "X-CLIENT-KEY", "73");
                var timestamp = MandatoryHeader(httpContext.Request, "X-TIMESTAMP", "73");
                var signature = MandatoryHeader(httpContext.Request, "X-SIGNATURE", "73");
                ValidateTimestamp(timestamp, "73");
                var grantType = MandatoryBodyString(body, "grantType", "73", 64);

                if (grantType != "client_credentials")
                {
                    throw Snap(400, "73", "01", "Invalid Field Format grantType");
                }

                var environment = PaymentIntegrationStore.InstructionEnvironment(hostEnvironment);
                var settings = await database.PaymentProviderSettings
                    .AsNoTracking()
                    .Where(x => x.Provider == PaymentProviders.Bca
                        && x.Environment == environment
                        && x.IsActive
                        && x.ProviderIdentifier == clientKey)
                    .ToListAsync(cancellationToken);
                var adapter = registry.Require(PaymentProviders.Bca);
                var authorized = settings.Any(setting =>
                    PaymentProviderCredentials.TryRead(adapter, protector, setting) is { } credentials
                    && credentials.TryGetValue("bcaPublicKey", out var publicKey)
                    && !string.IsNullOrWhiteSpace(publicKey)
                    && BcaPaymentAdapter.VerifyTokenSignature(publicKey, clientKey, timestamp, signature));

                if (!authorized)
                {
                    throw Snap(401, "73", "00", "Unauthorized. Signature");
                }

                var token = tokenService.Issue(clientKey);
                return Results.Ok(
                    new BcaTokenResponseView("2007300", "Successful", token, "bearer", BcaSnapTokenService.ExpiresIn));
            },
            cancellationToken);

    internal static Task<IResult> Inquiry(
        AccountingDbContext database,
        IBusinessPartnerDirectory partners,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        ExecuteVerifiedAsync(
            database,
            registry,
            protector,
            hostEnvironment,
            tokenService,
            httpContext,
            "24",
            async (body, call) =>
            {
                var inquiryRequestId = MandatoryBodyString(body, "inquiryRequestId", "24", 30);
                var trxDateInit = MandatoryBodyString(body, "trxDateInit", "24", 32);

                if (PaymentJson.ParseDate(trxDateInit) is null)
                {
                    throw Snap(400, "24", "01", "Invalid Field Format trxDateInit");
                }

                _ = RequiredChannelCode(body, "24");

                if (call.Instruction.Status == PaymentInstructionStatuses.Paid)
                {
                    throw Snap(404, "24", "14", "Paid Bill");
                }

                if (call.Instruction.Status != PaymentInstructionStatuses.Pending)
                {
                    throw Snap(404, "24", "19", "Invalid Bill/Virtual Account");
                }

                var partner = await partners.Find(call.Instruction.TenantId, call.Instruction.CustomerId, cancellationToken);
                var subCompany = BcaPaymentAdapter.SubCompany(call.Credentials);
                var amount = BcaMoney(call.Instruction.Amount, call.Instruction.Currency);
                var documentNumber = Truncate(call.Instruction.Number, 32);
                var response = new BcaInquiryResponseView(
                    "2002400",
                    "Successful",
                    new BcaInquiryDataView(
                        "00",
                        SuccessText(),
                        call.PartnerServiceId,
                        call.CustomerNo,
                        call.VirtualAccountNo,
                        CustomerName(partner?.Name),
                        "C",
                        inquiryRequestId,
                        amount,
                        subCompany,
                        [new BcaBillDetailView(BillNumber(call.Instruction), InvoiceText(), subCompany, amount, new Dictionary<string, string>())],
                        [new BcaFreeTextView(documentNumber, documentNumber)]));
                return Results.Ok(response);
            },
            cancellationToken);

    internal static Task<IResult> Payment(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        ExecuteVerifiedAsync(
            database,
            registry,
            protector,
            hostEnvironment,
            tokenService,
            httpContext,
            "25",
            async (body, call) =>
            {
                var paymentRequestId = MandatoryBodyString(body, "paymentRequestId", "25", 30);
                _ = RequiredChannelCode(body, "25");
                var trxDateTime = MandatoryBodyString(body, "trxDateTime", "25", 32);
                var trxAt = PaymentJson.ParseDate(trxDateTime)
                    ?? throw Snap(400, "25", "01", "Invalid Field Format trxDateTime");
                var flagAdvise = MandatoryBodyString(body, "flagAdvise", "25", 1);

                if (flagAdvise is not ("N" or "Y"))
                {
                    throw Snap(400, "25", "01", "Invalid Field Format flagAdvise");
                }

                var paid = RequiredAmount(body, "paidAmount", "25");
                var total = RequiredAmount(body, "totalAmount", "25");
                var referenceNo = OptionalBodyString(body, "referenceNo", "25", 32);
                referenceNo = string.IsNullOrWhiteSpace(referenceNo)
                    ? Truncate(paymentRequestId, 11)
                    : Truncate(referenceNo, 11);
                var expected = Amounts.RoundMoney(call.Instruction.Amount);

                if (Amounts.RoundMoney(paid.Amount) != expected
                    || Amounts.RoundMoney(total.Amount) != expected
                    || !string.Equals(paid.Currency, call.Instruction.Currency, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(total.Currency, call.Instruction.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    throw Snap(404, "25", "13", "Invalid amount");
                }

                if (call.Instruction.Status is not (PaymentInstructionStatuses.Pending or PaymentInstructionStatuses.Paid))
                {
                    throw Snap(404, "25", "19", "Invalid Bill/Virtual Account");
                }

                if (call.Instruction.Status == PaymentInstructionStatuses.Pending)
                {
                    var transactionId = string.IsNullOrWhiteSpace(referenceNo)
                        ? Truncate(paymentRequestId, 128)
                        : Truncate(referenceNo, 128);

                    try
                    {
                        await PaymentSettlement.ApplyAsync(
                            database,
                            scopeAuthorizer,
                            legalEntities,
                            partners,
                            fxRates,
                            numbering,
                            auditTrail,
                            httpContextAccessor,
                            httpContext,
                            call.Instruction,
                            new PaymentCallbackEvent(
                                call.Instruction.Reference,
                                expected,
                                call.Instruction.Currency,
                                transactionId,
                                PaymentInstructionStatuses.Paid,
                                trxAt,
                                null),
                            PaymentProviders.Bca,
                            cancellationToken);
                    }
                    catch (Rejection)
                    {
                        throw Snap(500, "25", "00", "General Error");
                    }
                }

                var partner = await partners.Find(call.Instruction.TenantId, call.Instruction.CustomerId, cancellationToken);
                var amount = BcaMoney(expected, call.Instruction.Currency);
                var response = new BcaPaymentResponseView(
                    "2002500",
                    "Successful",
                    new BcaPaymentDataView(
                        "00",
                        SuccessText(),
                        call.PartnerServiceId,
                        call.CustomerNo,
                        call.VirtualAccountNo,
                        CustomerName(partner?.Name),
                        paymentRequestId,
                        amount,
                        amount,
                        trxDateTime,
                        referenceNo));
                return Results.Ok(response);
            },
            cancellationToken);

    private static Task<IResult> ExecuteVerifiedAsync(
        AccountingDbContext database,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        string service,
        Func<JsonElement, BcaSnapCall, Task<IResult>> handle,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            httpContext,
            service,
            async (rawBody, body) =>
            {
                var call = await AuthenticateAsync(
                    database,
                    registry,
                    protector,
                    hostEnvironment,
                    tokenService,
                    httpContext,
                    rawBody,
                    body,
                    service,
                    cancellationToken);
                return await handle(body, call);
            },
            cancellationToken);

    private static async Task<IResult> ExecuteAsync(
        HttpContext httpContext,
        string service,
        Func<byte[], JsonElement, Task<IResult>> handle,
        CancellationToken cancellationToken)
    {
        try
        {
            RequireJsonContentType(httpContext.Request, service);
            var rawBody = await PaymentJson.ReadBodyAsync(httpContext.Request, cancellationToken);
            using var document = ParseBody(rawBody, service);
            return await handle(rawBody, document.RootElement);
        }
        catch (BcaSnapException exception)
        {
            return SnapError(exception);
        }
    }

    private static async Task<BcaSnapCall> AuthenticateAsync(
        AccountingDbContext database,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        byte[] rawBody,
        JsonElement body,
        string service,
        CancellationToken cancellationToken)
    {
        var token = BearerToken(httpContext.Request, service);
        var tokenClientId = tokenService.Validate(token)
            ?? throw Snap(401, service, "01", "Invalid Token (B2B)");
        var timestamp = MandatoryHeader(httpContext.Request, "X-TIMESTAMP", service);
        var signature = MandatoryHeader(httpContext.Request, "X-SIGNATURE", service);
        var partnerHeader = MandatoryHeader(httpContext.Request, "X-PARTNER-ID", service);
        var channelId = MandatoryHeader(httpContext.Request, "CHANNEL-ID", service);
        var externalId = MandatoryHeader(httpContext.Request, "X-EXTERNAL-ID", service);
        ValidateTimestamp(timestamp, service);

        Ensure(string.Equals(channelId, BcaPaymentAdapter.ChannelId, StringComparison.Ordinal), service, "CHANNEL-ID");
        Ensure(externalId.Length <= 36 && externalId.All(char.IsAsciiDigit), service, "X-EXTERNAL-ID");

        var partnerServiceId = MandatoryRawBodyString(body, "partnerServiceId", service, 8);
        Ensure(partnerServiceId.Length == 8, service, "partnerServiceId");

        var companyCode = partnerServiceId.TrimStart();
        Ensure(
            companyCode.Length > 0
            && companyCode.All(char.IsAsciiDigit)
            && string.Equals(partnerServiceId, companyCode.PadLeft(8, ' '), StringComparison.Ordinal),
            service,
            "partnerServiceId");

        var customerNo = MandatoryRawBodyString(body, "customerNo", service, 18);
        Ensure(customerNo.All(char.IsAsciiDigit), service, "customerNo");

        var virtualAccountNo = MandatoryRawBodyString(body, "virtualAccountNo", service, 26);
        Ensure(
            string.Equals(virtualAccountNo, partnerServiceId + customerNo, StringComparison.Ordinal),
            service,
            "virtualAccountNo");
        Ensure(string.Equals(partnerHeader, companyCode, StringComparison.Ordinal), service, "X-PARTNER-ID");

        var environment = PaymentIntegrationStore.InstructionEnvironment(hostEnvironment);
        var adapter = registry.Require(PaymentProviders.Bca);
        var settings = await database.PaymentProviderSettings
            .AsNoTracking()
            .Where(x => x.Provider == PaymentProviders.Bca
                && x.Environment == environment
                && x.ProviderAccount == companyCode)
            .ToListAsync(cancellationToken);
        var candidates = settings
            .Select(setting => (Setting: setting, Credentials: PaymentProviderCredentials.TryRead(adapter, protector, setting)))
            .Where(candidate => candidate.Credentials is { } credentials
                && credentials.TryGetValue("clientId", out var clientId)
                && credentials.TryGetValue("clientSecret", out var secret)
                && !string.IsNullOrWhiteSpace(secret)
                && string.Equals(clientId, tokenClientId, StringComparison.Ordinal))
            .Select(candidate => new BcaCredentialCandidate(candidate.Setting, candidate.Credentials!))
            .ToList();

        if (candidates.Count == 0)
        {
            throw Snap(401, service, "01", "Invalid Token (B2B)");
        }

        var instruction = await database.PaymentInstructions
            .FirstOrDefaultAsync(
                x => x.Provider == PaymentProviders.Bca
                    && x.Environment == environment
                    && x.ProviderToken == virtualAccountNo,
                cancellationToken);
        var signingInput = ServiceSigningInput(httpContext, rawBody, timestamp, token);

        if (instruction is null)
        {
            if (signingInput is null
                || !candidates.Any(candidate =>
                    VerifySignature(signingInput, signature, candidate.Credentials["clientSecret"])))
            {
                throw Snap(401, service, "00", "Unauthorized. Signature");
            }

            throw Snap(404, service, "12", "Invalid Bill/Virtual Account");
        }

        var matching = candidates.FirstOrDefault(candidate =>
            candidate.Setting.TenantId == instruction.TenantId
            && candidate.Setting.LegalEntityId == instruction.LegalEntityId);

        if (matching is null)
        {
            throw Snap(500, service, "00", "General Error");
        }

        var secrets = new List<string> { matching.Credentials["clientSecret"] };
        var snapshot = protector.TryUnprotect(instruction.CallbackSecretProtected);

        if (snapshot is not null && !secrets.Contains(snapshot, StringComparer.Ordinal))
        {
            secrets.Add(snapshot);
        }

        if (signingInput is null
            || !secrets.Any(secret => VerifySignature(signingInput, signature, secret)))
        {
            throw Snap(401, service, "00", "Unauthorized. Signature");
        }

        return new BcaSnapCall(instruction, matching.Credentials, partnerServiceId, customerNo, virtualAccountNo);
    }

    private static string? ServiceSigningInput(HttpContext httpContext, byte[] rawBody, string timestamp, string token)
    {
        try
        {
            var minified = MinifyJson(Encoding.UTF8.GetString(rawBody));
            var bodyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(minified))).ToLowerInvariant();
            return $"POST:{PaymentJson.RequestPath(httpContext.Request)}:{token}:{bodyHash}:{timestamp}";
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool VerifySignature(string signingInput, string signature, string secret) =>
        PaymentJson.FixedTimeEquals(
            Convert.ToBase64String(
                HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signingInput))),
            signature);

    private static string MinifyJson(string json)
    {
        var builder = new StringBuilder(json.Length);
        var inString = false;

        for (var index = 0; index < json.Length; index++)
        {
            var character = json[index];

            if (inString && character == '\\')
            {
                builder.Append(character);

                if (++index >= json.Length)
                {
                    throw new FormatException();
                }

                builder.Append(json[index]);
                continue;
            }

            if (character == '"')
            {
                inString = !inString;
            }

            if (inString || character is not (' ' or '\t' or '\n' or '\r'))
            {
                builder.Append(character);
            }
        }

        return inString ? throw new FormatException() : builder.ToString();
    }

    private static void RequireJsonContentType(HttpRequest request, string service) =>
        Ensure(
            !string.IsNullOrWhiteSpace(request.ContentType)
            && request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase),
            service,
            "Content-Type");

    private static JsonDocument ParseBody(byte[] rawBody, string service)
    {
        try
        {
            var document = JsonDocument.Parse(rawBody);

            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
        }
        catch (JsonException)
        {
        }

        throw Snap(400, service, "00", "Bad Request");
    }

    private static string MandatoryHeader(HttpRequest request, string name, string service) =>
        request.Headers[name].ToString().Trim() is { Length: > 0 } value
            ? value
            : throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");

    private static string BearerToken(HttpRequest request, string service)
    {
        const string prefix = "Bearer ";
        var header = request.Headers.Authorization.ToString().Trim();
        return header.StartsWith(prefix, StringComparison.Ordinal) && header.Length > prefix.Length
            ? header[prefix.Length..].Trim()
            : throw Snap(401, service, "01", "Invalid Token (B2B)");
    }

    private static void ValidateTimestamp(string timestamp, string service)
    {
        Ensure(
            DateTimeOffset.TryParse(
                timestamp,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed),
            service,
            "X-TIMESTAMP");

        if (Math.Abs((DateTimeOffset.UtcNow - parsed).TotalSeconds) > MaxTimestampSkewSeconds)
        {
            throw Snap(401, service, "00", "Unauthorized. X-TIMESTAMP outside allowed skew");
        }
    }

    private static string MandatoryBodyString(JsonElement body, string name, string service, int maxLength) =>
        BodyString(body, name, service, maxLength, true);

    private static string MandatoryRawBodyString(JsonElement body, string name, string service, int maxLength) =>
        BodyString(body, name, service, maxLength, false);

    private static string BodyString(JsonElement body, string name, string service, int maxLength, bool trim)
    {
        var element = RequiredProperty(body, name, service);
        Ensure(element.ValueKind == JsonValueKind.String, service, name);
        var value = trim ? (element.GetString() ?? "").Trim() : element.GetString() ?? "";

        if (value.Length == 0)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        return value.Length <= maxLength
            ? value
            : throw Snap(400, service, "01", $"Invalid Field Format {name}");
    }

    private static string? OptionalBodyString(JsonElement body, string name, string service, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        Ensure(element.ValueKind == JsonValueKind.String, service, name);
        var value = (element.GetString() ?? "").Trim();
        return value.Length <= maxLength
            ? value
            : throw Snap(400, service, "01", $"Invalid Field Format {name}");
    }

    private static string RequiredChannelCode(JsonElement body, string service)
    {
        var value = ScalarText(RequiredProperty(body, "channelCode", service), service, "channelCode");

        if (value.Length == 0)
        {
            throw Snap(400, service, "02", "Invalid Mandatory Field channelCode");
        }

        Ensure(value.Length == 4 && value.All(char.IsAsciiDigit), service, "channelCode");
        return value;
    }

    private static BcaParsedAmount RequiredAmount(JsonElement body, string name, string service)
    {
        var element = RequiredProperty(body, name, service);
        Ensure(element.ValueKind == JsonValueKind.Object, service, name);
        var raw = ScalarText(RequiredProperty(element, $"{name}.value", service), service, $"{name}.value");

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}.value");
        }

        var currencyElement = RequiredProperty(element, $"{name}.currency", service);
        Ensure(currencyElement.ValueKind == JsonValueKind.String, service, $"{name}.currency");
        var currency = (currencyElement.GetString() ?? "").Trim();

        if (currency.Length == 0)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}.currency");
        }

        Ensure(currency.Length == 3, service, $"{name}.currency");
        return new BcaParsedAmount(amount, currency.ToUpperInvariant());
    }

    private static JsonElement RequiredProperty(JsonElement body, string name, string service) =>
        body.TryGetProperty(name, out var element) && element.ValueKind != JsonValueKind.Null
            ? element
            : throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");

    private static void Ensure(bool valid, string service, string field)
    {
        if (!valid)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {field}");
        }
    }

    private static string ScalarText(JsonElement element, string service, string field) =>
        element.ValueKind switch
        {
            JsonValueKind.String => (element.GetString() ?? "").Trim(),
            JsonValueKind.Number => element.GetRawText(),
            _ => throw Snap(400, service, "01", $"Invalid Field Format {field}")
        };

    private static BcaLocalizedTextView SuccessText() => new("Success", "Sukses");

    private static BcaLocalizedTextView InvoiceText() => new("Invoice", "Tagihan");

    private static BcaAmountView BcaMoney(decimal amount, string currency) =>
        new(amount.ToString("0.00", CultureInfo.InvariantCulture), currency);

    private static string BillNumber(PaymentInstruction instruction) =>
        instruction.Number.Length <= 18
            ? instruction.Number
            : instruction.Id.ToString("N")[..18];

    private static string CustomerName(string? name)
    {
        var value = Truncate(name, 30);
        return value.Length == 0 ? "Customer" : value;
    }

    private static string Truncate(string? value, int maxLength)
    {
        var text = (value ?? "").Trim();
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static BcaSnapException Snap(int status, string service, string caseCode, string message) =>
        new($"{status}{service}{caseCode}", message, status);

    private static IResult SnapError(BcaSnapException exception) =>
        Results.Json(
            new Dictionary<string, object?>
            {
                ["responseCode"] = exception.ResponseCode,
                ["responseMessage"] = exception.ResponseMessage
            },
            statusCode: exception.Status);
}
