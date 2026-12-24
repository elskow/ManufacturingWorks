using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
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
    private readonly IDataProtector protector = provider.CreateProtector("ManufacturingWorks.Accounting.BcaSnap.Token.v1");

    internal string Issue(string clientId)
    {
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(TtlSeconds).ToUnixTimeSeconds();
        var payload = $"{clientId}\n{expiresAt}";
        return WebEncoders.Base64UrlEncode(protector.Protect(Encoding.UTF8.GetBytes(payload)));
    }

    internal string? Validate(string token)
    {
        try
        {
            var bytes = protector.Unprotect(WebEncoders.Base64UrlDecode(token));
            var payload = Encoding.UTF8.GetString(bytes);
            var separator = payload.IndexOf('\n');

            if (separator <= 0
                || !long.TryParse(
                    payload[(separator + 1)..],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var expiresAt)
                || expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                return null;
            }

            return payload[..separator];
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

internal sealed record BcaTokenResponseView(
    string ResponseCode,
    string ResponseMessage,
    string AccessToken,
    string TokenType,
    string ExpiresIn);

internal sealed record BcaLocalizedTextView(string English, string Indonesia);

internal sealed record BcaAmountView(string Value, string Currency);

internal sealed record BcaBillDetailView(
    string BillNo,
    BcaLocalizedTextView BillDescription,
    string BillSubCompany,
    BcaAmountView BillAmount,
    IReadOnlyDictionary<string, string> AdditionalInfo);

internal sealed record BcaFreeTextView(string English, string Indonesia);

internal sealed record BcaInquiryDataView(
    string InquiryStatus,
    BcaLocalizedTextView InquiryReason,
    string PartnerServiceId,
    string CustomerNo,
    string VirtualAccountNo,
    string VirtualAccountName,
    string VirtualAccountTrxType,
    string InquiryRequestId,
    BcaAmountView TotalAmount,
    string SubCompany,
    IReadOnlyList<BcaBillDetailView> BillDetails,
    IReadOnlyList<BcaFreeTextView> FreeTexts);

internal sealed record BcaInquiryResponseView(
    string ResponseCode,
    string ResponseMessage,
    BcaInquiryDataView VirtualAccountData);

internal sealed record BcaPaymentDataView(
    string PaymentFlagStatus,
    BcaLocalizedTextView PaymentFlagReason,
    string PartnerServiceId,
    string CustomerNo,
    string VirtualAccountNo,
    string VirtualAccountName,
    string PaymentRequestId,
    BcaAmountView PaidAmount,
    BcaAmountView TotalAmount,
    string TrxDateTime,
    string ReferenceNo);

internal sealed record BcaPaymentResponseView(
    string ResponseCode,
    string ResponseMessage,
    BcaPaymentDataView VirtualAccountData);

internal sealed class BcaSnapException(string responseCode, string responseMessage, int status) : Exception(responseMessage)
{
    internal string ResponseCode { get; } = responseCode;
    internal string ResponseMessage { get; } = responseMessage;
    internal int Status { get; } = status;
}

internal sealed record BcaCredentialCandidate(
    PaymentProviderSetting Setting,
    IReadOnlyDictionary<string, string> Credentials);

internal sealed record BcaSnapCall(
    PaymentInstruction Instruction,
    IReadOnlyDictionary<string, string> Credentials,
    string PartnerServiceId,
    string CustomerNo,
    string VirtualAccountNo);

internal sealed record BcaParsedAmount(decimal Amount, string Currency);

internal static class BcaSnapEndpoints
{
    private const double MaxTimestampSkewSeconds = 300d;

    internal static async Task<IResult> AccessToken(
        AccountingDbContext database,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        try
        {
            RequireJsonContentType(httpContext.Request, "73");
            var rawBody = await ReadBodyAsync(httpContext.Request, cancellationToken);
            using var document = ParseBody(rawBody, "73");
            var body = document.RootElement;
            var clientKey = MandatoryHeader(httpContext.Request, "X-CLIENT-KEY", "73");
            var timestamp = MandatoryHeader(httpContext.Request, "X-TIMESTAMP", "73");
            var signature = MandatoryHeader(httpContext.Request, "X-SIGNATURE", "73");
            ValidateTimestamp(timestamp, "73");

            if (!body.TryGetProperty("grantType", out var grantTypeElement)
                || grantTypeElement.ValueKind == JsonValueKind.Null)
            {
                throw Snap(400, "73", "02", "Invalid Mandatory Field grantType");
            }

            if (grantTypeElement.ValueKind != JsonValueKind.String)
            {
                throw Snap(400, "73", "01", "Invalid Field Format grantType");
            }

            var grantType = (grantTypeElement.GetString() ?? "").Trim();

            if (grantType.Length == 0)
            {
                throw Snap(400, "73", "02", "Invalid Mandatory Field grantType");
            }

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
            var authorized = false;

            foreach (var setting in settings)
            {
                var credentials = TryReadCredentials(adapter, protector, setting);

                if (credentials is not null
                    && credentials.TryGetValue("bcaPublicKey", out var publicKey)
                    && !string.IsNullOrWhiteSpace(publicKey)
                    && BcaPaymentAdapter.VerifyTokenSignature(publicKey, clientKey, timestamp, signature))
                {
                    authorized = true;
                    break;
                }
            }

            if (!authorized)
            {
                throw Snap(401, "73", "00", "Unauthorized. Signature");
            }

            var token = tokenService.Issue(clientKey);
            return Results.Ok(new BcaTokenResponseView("2007300", "Successful", token, "bearer", BcaSnapTokenService.ExpiresIn));
        }
        catch (BcaSnapException exception)
        {
            return SnapError(exception);
        }
    }

    internal static async Task<IResult> Inquiry(
        AccountingDbContext database,
        IBusinessPartnerDirectory partners,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        BcaSnapTokenService tokenService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        try
        {
            RequireJsonContentType(httpContext.Request, "24");
            var rawBody = await ReadBodyAsync(httpContext.Request, cancellationToken);
            using var document = ParseBody(rawBody, "24");
            var body = document.RootElement;
            var call = await AuthenticateAsync(
                database,
                registry,
                protector,
                hostEnvironment,
                tokenService,
                httpContext,
                rawBody,
                body,
                "24",
                cancellationToken);
            var inquiryRequestId = MandatoryBodyString(body, "inquiryRequestId", "24", 30);
            var trxDateInit = MandatoryBodyString(body, "trxDateInit", "24", 32);

            if (ParseDate(trxDateInit) is null)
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
            var name = CustomerName(partner?.Name);
            var subCompany = BcaPaymentAdapter.SubCompany(call.Credentials);
            var amount = BcaMoney(call.Instruction.Amount, call.Instruction.Currency);
            var billNo = BillNumber(call.Instruction);
            var documentNumber = Truncate(call.Instruction.Number, 32);
            var response = new BcaInquiryResponseView(
                "2002400",
                "Successful",
                new BcaInquiryDataView(
                    "00",
                    new BcaLocalizedTextView("Success", "Sukses"),
                    call.PartnerServiceId,
                    call.CustomerNo,
                    call.VirtualAccountNo,
                    name,
                    "C",
                    inquiryRequestId,
                    amount,
                    subCompany,
                    [
                        new BcaBillDetailView(
                            billNo,
                            new BcaLocalizedTextView("Invoice", "Tagihan"),
                            subCompany,
                            amount,
                            new Dictionary<string, string>()),
                    ],
                    [new BcaFreeTextView(documentNumber, documentNumber)]));
            return Results.Ok(response);
        }
        catch (BcaSnapException exception)
        {
            return SnapError(exception);
        }
    }

    internal static async Task<IResult> Payment(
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
        CancellationToken cancellationToken)
    {
        try
        {
            RequireJsonContentType(httpContext.Request, "25");
            var rawBody = await ReadBodyAsync(httpContext.Request, cancellationToken);
            using var document = ParseBody(rawBody, "25");
            var body = document.RootElement;
            var call = await AuthenticateAsync(
                database,
                registry,
                protector,
                hostEnvironment,
                tokenService,
                httpContext,
                rawBody,
                body,
                "25",
                cancellationToken);
            var paymentRequestId = MandatoryBodyString(body, "paymentRequestId", "25", 30);
            _ = RequiredChannelCode(body, "25");
            var trxDateTime = MandatoryBodyString(body, "trxDateTime", "25", 32);
            var trxAt = ParseDate(trxDateTime)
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

            if (call.Instruction.Status is PaymentInstructionStatuses.Expired
                or PaymentInstructionStatuses.Failed
                or PaymentInstructionStatuses.Cancelled)
            {
                throw Snap(404, "25", "19", "Invalid Bill/Virtual Account");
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
            var name = CustomerName(partner?.Name);
            var response = new BcaPaymentResponseView(
                "2002500",
                "Successful",
                new BcaPaymentDataView(
                    "00",
                    new BcaLocalizedTextView("Success", "Sukses"),
                    call.PartnerServiceId,
                    call.CustomerNo,
                    call.VirtualAccountNo,
                    name,
                    paymentRequestId,
                    BcaMoney(expected, call.Instruction.Currency),
                    BcaMoney(expected, call.Instruction.Currency),
                    trxDateTime,
                    referenceNo));
            return Results.Ok(response);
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

        if (!string.Equals(channelId, BcaPaymentAdapter.ChannelId, StringComparison.Ordinal))
        {
            throw Snap(400, service, "01", "Invalid Field Format CHANNEL-ID");
        }

        if (externalId.Length > 36 || externalId.Any(ch => !char.IsAsciiDigit(ch)))
        {
            throw Snap(400, service, "01", "Invalid Field Format X-EXTERNAL-ID");
        }

        var partnerServiceId = MandatoryRawBodyString(body, "partnerServiceId", service, 8);

        if (partnerServiceId.Length != 8)
        {
            throw Snap(400, service, "01", "Invalid Field Format partnerServiceId");
        }

        var companyCode = partnerServiceId.TrimStart();

        if (companyCode.Length == 0
            || companyCode.Any(ch => !char.IsAsciiDigit(ch))
            || !string.Equals(partnerServiceId, companyCode.PadLeft(8, ' '), StringComparison.Ordinal))
        {
            throw Snap(400, service, "01", "Invalid Field Format partnerServiceId");
        }

        var customerNo = MandatoryRawBodyString(body, "customerNo", service, 18);

        if (customerNo.Any(ch => !char.IsAsciiDigit(ch)))
        {
            throw Snap(400, service, "01", "Invalid Field Format customerNo");
        }

        var virtualAccountNo = MandatoryRawBodyString(body, "virtualAccountNo", service, 26);

        if (!string.Equals(virtualAccountNo, partnerServiceId + customerNo, StringComparison.Ordinal))
        {
            throw Snap(400, service, "01", "Invalid Field Format virtualAccountNo");
        }

        if (!string.Equals(partnerHeader, companyCode, StringComparison.Ordinal))
        {
            throw Snap(400, service, "01", "Invalid Field Format X-PARTNER-ID");
        }

        var environment = PaymentIntegrationStore.InstructionEnvironment(hostEnvironment);
        var adapter = registry.Require(PaymentProviders.Bca);
        var settings = await database.PaymentProviderSettings
            .AsNoTracking()
            .Where(x => x.Provider == PaymentProviders.Bca
                && x.Environment == environment
                && x.ProviderAccount == companyCode)
            .ToListAsync(cancellationToken);
        var candidates = new List<BcaCredentialCandidate>();

        foreach (var setting in settings)
        {
            var credentials = TryReadCredentials(adapter, protector, setting);

            if (credentials is null)
            {
                continue;
            }

            if (credentials.TryGetValue("clientId", out var clientId)
                && credentials.TryGetValue("clientSecret", out var secret)
                && !string.IsNullOrWhiteSpace(secret)
                && string.Equals(clientId, tokenClientId, StringComparison.Ordinal))
            {
                candidates.Add(new BcaCredentialCandidate(setting, credentials));
            }
        }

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

        if (instruction is null)
        {
            if (!candidates.Any(candidate => VerifyServiceSignature(
                    httpContext,
                    rawBody,
                    timestamp,
                    token,
                    signature,
                    candidate.Credentials["clientSecret"])))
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
        var snapshot = TryUnprotect(protector, instruction.CallbackSecretProtected);

        if (snapshot is not null && !secrets.Contains(snapshot, StringComparer.Ordinal))
        {
            secrets.Add(snapshot);
        }

        if (!secrets.Any(secret => VerifyServiceSignature(httpContext, rawBody, timestamp, token, signature, secret)))
        {
            throw Snap(401, service, "00", "Unauthorized. Signature");
        }

        return new BcaSnapCall(instruction, matching.Credentials, partnerServiceId, customerNo, virtualAccountNo);
    }

    private static IReadOnlyDictionary<string, string>? TryReadCredentials(
        IPaymentProviderAdapter adapter,
        PaymentSecretProtector protector,
        PaymentProviderSetting setting)
    {
        try
        {
            return PaymentProviderCredentials.Read(adapter, protector, setting);
        }
        catch (Rejection)
        {
            return null;
        }
    }

    private static string? TryUnprotect(PaymentSecretProtector protector, string protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            return protector.Unprotect(protectedValue);
        }
        catch (Rejection)
        {
            return null;
        }
    }

    private static bool VerifyServiceSignature(
        HttpContext httpContext,
        byte[] rawBody,
        string timestamp,
        string token,
        string signature,
        string secret)
    {
        string minified;

        try
        {
            minified = MinifyJson(Encoding.UTF8.GetString(rawBody));
        }
        catch (FormatException)
        {
            return false;
        }

        var requestPath = (httpContext.Request.PathBase.Value ?? "") + (httpContext.Request.Path.Value ?? "/");
        var bodyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(minified))).ToLowerInvariant();
        var stringToSign = $"POST:{requestPath}:{token}:{bodyHash}:{timestamp}";
        var expected = Convert.ToBase64String(
            HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(stringToSign)));
        return PaymentJson.FixedTimeEquals(expected, signature);
    }

    private static string MinifyJson(string json)
    {
        var builder = new StringBuilder(json.Length);
        var inString = false;

        for (var index = 0; index < json.Length; index++)
        {
            var character = json[index];

            if (inString)
            {
                builder.Append(character);

                if (character == '\\')
                {
                    if (index + 1 >= json.Length)
                    {
                        throw new FormatException();
                    }

                    builder.Append(json[++index]);
                }
                else if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (character == '"')
            {
                inString = true;
                builder.Append(character);
            }
            else if (character is not (' ' or '\t' or '\n' or '\r'))
            {
                builder.Append(character);
            }
        }

        if (inString)
        {
            throw new FormatException();
        }

        return builder.ToString();
    }

    private static void RequireJsonContentType(HttpRequest request, string service)
    {
        if (string.IsNullOrWhiteSpace(request.ContentType)
            || !request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            throw Snap(400, service, "01", "Invalid Field Format Content-Type");
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private static JsonDocument ParseBody(byte[] rawBody, string service)
    {
        try
        {
            var document = JsonDocument.Parse(rawBody);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                throw Snap(400, service, "00", "Bad Request");
            }

            return document;
        }
        catch (JsonException)
        {
            throw Snap(400, service, "00", "Bad Request");
        }
    }

    private static string MandatoryHeader(HttpRequest request, string name, string service)
    {
        var value = request.Headers[name].ToString().Trim();

        if (value.Length == 0)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        return value;
    }

    private static string BearerToken(HttpRequest request, string service)
    {
        var header = request.Headers.Authorization.ToString().Trim();
        const string prefix = "Bearer ";

        if (!header.StartsWith(prefix, StringComparison.Ordinal) || header.Length <= prefix.Length)
        {
            throw Snap(401, service, "01", "Invalid Token (B2B)");
        }

        return header[prefix.Length..].Trim();
    }

    private static void ValidateTimestamp(string timestamp, string service)
    {
        if (!DateTimeOffset.TryParse(
                timestamp,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            throw Snap(400, service, "01", "Invalid Field Format X-TIMESTAMP");
        }

        if (Math.Abs((DateTimeOffset.UtcNow - parsed).TotalSeconds) > MaxTimestampSkewSeconds)
        {
            throw Snap(401, service, "00", "Unauthorized. X-TIMESTAMP outside allowed skew");
        }
    }

    private static string MandatoryBodyString(JsonElement body, string name, string service, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        var value = (element.GetString() ?? "").Trim();

        if (value.Length == 0)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        if (value.Length > maxLength)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        return value;
    }

    private static string MandatoryRawBodyString(JsonElement body, string name, string service, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        var value = element.GetString() ?? "";

        if (value.Length == 0)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        if (value.Length > maxLength)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        return value;
    }

    private static string? OptionalBodyString(JsonElement body, string name, string service, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        var value = (element.GetString() ?? "").Trim();

        if (value.Length > maxLength)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        return value;
    }

    private static string RequiredChannelCode(JsonElement body, string service)
    {
        if (!body.TryGetProperty("channelCode", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            throw Snap(400, service, "02", "Invalid Mandatory Field channelCode");
        }

        var value = element.ValueKind switch
        {
            JsonValueKind.String => (element.GetString() ?? "").Trim(),
            JsonValueKind.Number => element.GetRawText(),
            _ => throw Snap(400, service, "01", "Invalid Field Format channelCode"),
        };

        if (value.Length == 0)
        {
            throw Snap(400, service, "02", "Invalid Mandatory Field channelCode");
        }

        if (value.Length != 4 || value.Any(ch => !char.IsAsciiDigit(ch)))
        {
            throw Snap(400, service, "01", "Invalid Field Format channelCode");
        }

        return value;
    }

    private static BcaParsedAmount RequiredAmount(JsonElement body, string name, string service)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}");
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}");
        }

        if (!element.TryGetProperty("value", out var valueElement) || valueElement.ValueKind == JsonValueKind.Null)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}.value");
        }

        var raw = valueElement.ValueKind switch
        {
            JsonValueKind.String => (valueElement.GetString() ?? "").Trim(),
            JsonValueKind.Number => valueElement.GetRawText(),
            _ => throw Snap(400, service, "01", $"Invalid Field Format {name}.value"),
        };

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}.value");
        }

        if (!element.TryGetProperty("currency", out var currencyElement) || currencyElement.ValueKind == JsonValueKind.Null)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}.currency");
        }

        if (currencyElement.ValueKind != JsonValueKind.String)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}.currency");
        }

        var currency = (currencyElement.GetString() ?? "").Trim();

        if (currency.Length == 0)
        {
            throw Snap(400, service, "02", $"Invalid Mandatory Field {name}.currency");
        }

        if (currency.Length != 3)
        {
            throw Snap(400, service, "01", $"Invalid Field Format {name}.currency");
        }

        return new BcaParsedAmount(amount, currency.ToUpperInvariant());
    }

    private static DateTimeOffset? ParseDate(string value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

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
                ["responseMessage"] = exception.ResponseMessage,
            },
            statusCode: exception.Status);
}
