using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal sealed record PaymentProviderCredentialFieldView(
    string Key, string Label, string Description, bool Secret, bool Required, int MaxLength, bool Multiline);

internal sealed record PaymentProviderCallbackView(string Label, string Path, string Url, string Description);

internal sealed record PaymentProviderBankView(string Code, string Label);

internal sealed record PaymentProviderMethodView(
    string Code, string Label, IReadOnlyList<PaymentProviderBankView> Banks);

internal sealed record PaymentProviderItemView(
    string Code, string Name, string Description, string CallbackPath, string CallbackUrl,
    IReadOnlyList<PaymentProviderCallbackView> Callbacks,
    IReadOnlyList<PaymentProviderCredentialFieldView> CredentialFields,
    IReadOnlyList<PaymentProviderMethodView> Methods);

internal sealed record PaymentProviderCatalogView(
    string InstructionEnvironment, IReadOnlyList<PaymentProviderItemView> Providers);

internal sealed record PaymentProviderSettingRequest(
    Guid LegalEntityId, string? Provider, string? Environment,
    Dictionary<string, string>? Credentials, bool? IsActive);

internal sealed record PaymentProviderSettingView(
    Guid Id, Guid LegalEntityId, string Provider, string Environment, bool IsActive,
    IReadOnlyList<string> ConfiguredFields, int CredentialVersion, DateTimeOffset UpdatedAt, int Version);

internal static class PaymentProviderSettingsEndpoints
{
    internal static IResult Catalog(
        PaymentProviderRegistry registry,
        IHostEnvironment hostEnvironment,
        IConfiguration configuration,
        HttpContext httpContext)
    {
        var publicBase = PublicBaseUrl(configuration, httpContext);
        return Results.Ok(new PaymentProviderCatalogView(
            PaymentIntegrationStore.InstructionEnvironment(hostEnvironment),
            registry.All.Select(adapter => CatalogView(adapter.Descriptor, publicBase)).ToList()));
    }

    private static PaymentProviderItemView CatalogView(PaymentProviderDescriptor descriptor, string publicBase) =>
        new(
            descriptor.Code,
            descriptor.Name,
            descriptor.Description,
            descriptor.CallbackPath,
            publicBase + descriptor.CallbackPath,
            descriptor.CallbackList
                .Select(callback => new PaymentProviderCallbackView(
                    callback.Label, callback.Path, publicBase + callback.Path, callback.Description))
                .ToList(),
            descriptor.CredentialFields
                .Select(field => new PaymentProviderCredentialFieldView(
                    field.Key, field.Label, field.Description, field.Secret, field.Required, field.MaxLength, field.Multiline))
                .ToList(),
            descriptor.Methods
                .Select(method => new PaymentProviderMethodView(
                    method.Code,
                    method.Label,
                    method.Banks.Select(bank => new PaymentProviderBankView(bank.Code, bank.Label)).ToList()))
                .ToList());

    internal static async Task<IResult> List(
        Guid? legalEntityId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var entityId = AccountingRequest.RequireLegalEntityId(legalEntityId);

        var session = principal.Session();
        await scopeAuthorizer.Demand(AccountingPermissions.Read, entityId, cancellationToken);

        var rows = await database.PaymentProviderSettings
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId && x.LegalEntityId == entityId)
            .OrderBy(x => x.Provider)
            .ThenBy(x => x.Environment)
            .ToListAsync(cancellationToken);

        return Results.Ok(rows.Select(setting => View(setting, registry, protector)).ToList());
    }

    internal static async Task<IResult> Update(
        PaymentProviderSettingRequest body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A payment provider settings body is required.",
                "body",
                "Required.");
        }

        var legalEntityId = AccountingRequest.RequireLegalEntityId(body.LegalEntityId);
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, legalEntityId, cancellationToken);
        _ = await Subledger.RequireActiveEntityForTenantAsync(legalEntities, tenantId, legalEntityId, cancellationToken);

        var adapter = registry.Require(body.Provider);
        var descriptor = adapter.Descriptor;
        var environment = PaymentEnvironments.Normalize(body.Environment);
        var existing = await database.PaymentProviderSettings.FirstOrDefaultAsync(
            x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId
                && x.Provider == descriptor.Code && x.Environment == environment,
            cancellationToken);

        if (existing is not null)
        {
            request.RequireVersion(existing.Version);
        }

        var existingCredentials = ReadExistingCredentials(existing, adapter, protector);
        var submittedValues = new Dictionary<string, string>(StringComparer.Ordinal);
        var submitted = body.Credentials ?? new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in submitted)
        {
            var field = descriptor.FindField(pair.Key)
                ?? throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    "The payment provider credential field is not supported.",
                    $"credentials.{pair.Key}", "Unknown field.");

            if (!submittedValues.TryAdd(field.Key, pair.Value ?? ""))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    "The payment provider credential field is duplicated.",
                    $"credentials.{field.Key}", "Duplicate field.");
            }
        }

        var credentials = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in descriptor.CredentialFields)
        {
            var value = (submittedValues.TryGetValue(field.Key, out var submittedValue)
                    && !string.IsNullOrWhiteSpace(submittedValue))
                ? submittedValue
                : (existingCredentials.TryGetValue(field.Key, out var existingValue)
                    && !string.IsNullOrWhiteSpace(existingValue))
                    ? existingValue
                    : null;

            if (value is not null)
            {
                credentials[field.Key] = PaymentProviderCredentials.ValidateField(field, value);
                continue;
            }

            if (field.Required)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    $"{field.Label} is required.",
                    $"credentials.{field.Key}", "Required.");
            }
        }

        if (adapter is IPaymentProviderCredentialValidator validator)
        {
            validator.ValidateCredentials(credentials);
        }

        var publicIdentity = adapter is IPaymentProviderPublicIdentity identityProvider
            ? identityProvider.PublicIdentity(credentials)
            : null;
        var credentialsChanged = existing is null || !CredentialsEqual(existingCredentials, credentials);
        var isActive = body.IsActive ?? existing?.IsActive ?? true;
        var existingView = existing is null ? null : View(existing, registry, protector);
        PaymentProviderSetting updated;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (existing is null)
        {
            updated = new PaymentProviderSetting
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = legalEntityId,
                Provider = descriptor.Code,
                Environment = environment,
                CredentialsProtected = PaymentProviderCredentials.Protect(protector, credentials),
                ProviderIdentifier = publicIdentity?.Identifier,
                ProviderAccount = publicIdentity?.Account,
                CredentialVersion = 1,
                IsActive = isActive,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 1
            };
            database.PaymentProviderSettings.Add(updated);
        }
        else
        {
            updated = existing with
            {
                CredentialsProtected = credentialsChanged
                    ? PaymentProviderCredentials.Protect(protector, credentials)
                    : existing.CredentialsProtected,
                ProviderIdentifier = publicIdentity?.Identifier,
                ProviderAccount = publicIdentity?.Account,
                CredentialVersion = credentialsChanged
                    ? existing.CredentialVersion + 1
                    : existing.CredentialVersion,
                IsActive = isActive,
                UpdatedAt = now,
                Version = existing.Version + 1
            };
            database.Entry(existing).CurrentValues.SetValues(updated);
        }

        try
        {
            await Subledger.SaveAndCommitAsync(database, transaction, cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException
            || (exception is DbUpdateException updateException && DatabaseErrors.IsUniqueViolation(updateException)))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The payment provider settings were changed by another request.",
                "legalEntityId", legalEntityId.ToString());
        }

        var view = View(updated, registry, protector);

        await auditTrail.Append(
            new AuditEntry(
                existing is null ? "accounting.payment_provider.created" : "accounting.payment_provider.updated",
                nameof(PaymentProviderSetting), updated.Id, updated.LegalEntityId,
                existingView, view, tenantId, session.UserId),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(view);
    }

    private static Dictionary<string, string> ReadExistingCredentials(
        PaymentProviderSetting? setting,
        IPaymentProviderAdapter adapter,
        PaymentSecretProtector protector) =>
        setting is not null && PaymentProviderCredentials.TryRead(adapter, protector, setting) is { } credentials
            ? new(credentials, StringComparer.Ordinal)
            : new(StringComparer.Ordinal);

    private static bool CredentialsEqual(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out var value)
            && string.Equals(value, pair.Value, StringComparison.Ordinal));

    private static PaymentProviderSettingView View(
        PaymentProviderSetting setting,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector) =>
        new(
            setting.Id,
            setting.LegalEntityId,
            setting.Provider,
            setting.Environment,
            setting.IsActive,
            ConfiguredFields(setting, registry, protector),
            setting.CredentialVersion,
            setting.UpdatedAt,
            setting.Version);

    private static IReadOnlyList<string> ConfiguredFields(
        PaymentProviderSetting setting,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector)
    {
        var adapter = registry.Find(setting.Provider);
        return adapter is not null
            && PaymentProviderCredentials.TryRead(adapter, protector, setting) is { } credentials
            ? adapter.Descriptor.CredentialFields
                .Where(field => credentials.TryGetValue(field.Key, out var value)
                    && !string.IsNullOrWhiteSpace(value))
                .Select(field => field.Key)
                .ToList()
            : [];
    }

    private static string PublicBaseUrl(IConfiguration configuration, HttpContext httpContext)
    {
        var configured = configuration["Api:PublicUrl"]?.Trim();

        if (!string.IsNullOrWhiteSpace(configured)
            && Uri.TryCreate(configured, UriKind.Absolute, out var publicUri)
            && publicUri.Scheme is "http" or "https")
        {
            return configured.TrimEnd('/');
        }

        return $"{httpContext.Request.Scheme}://{httpContext.Request.Host}".TrimEnd('/');
    }
}
