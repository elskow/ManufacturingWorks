using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal sealed record PaymentProviderCredentialFieldView(
    string Key,
    string Label,
    string Description,
    bool Secret,
    bool Required,
    int MaxLength,
    bool Multiline);

internal sealed record PaymentProviderCallbackView(
    string Label,
    string Path,
    string Url,
    string Description);

internal sealed record PaymentProviderBankView(string Code, string Label);

internal sealed record PaymentProviderMethodView(
    string Code,
    string Label,
    IReadOnlyList<PaymentProviderBankView> Banks);

internal sealed record PaymentProviderItemView(
    string Code,
    string Name,
    string Description,
    string CallbackPath,
    string CallbackUrl,
    IReadOnlyList<PaymentProviderCallbackView> Callbacks,
    IReadOnlyList<PaymentProviderCredentialFieldView> CredentialFields,
    IReadOnlyList<PaymentProviderMethodView> Methods);

internal sealed record PaymentProviderCatalogView(
    string InstructionEnvironment,
    IReadOnlyList<PaymentProviderItemView> Providers);

internal sealed record PaymentProviderSettingRequest(
    Guid LegalEntityId,
    string? Provider,
    string? Environment,
    Dictionary<string, string>? Credentials,
    bool? IsActive);

internal sealed record PaymentProviderSettingView(
    Guid Id,
    Guid LegalEntityId,
    string Provider,
    string Environment,
    bool IsActive,
    IReadOnlyList<string> ConfiguredFields,
    int CredentialVersion,
    DateTimeOffset UpdatedAt,
    int Version);

internal static class PaymentProviderSettingsEndpoints
{
    internal static IResult Catalog(
        PaymentProviderRegistry registry,
        IHostEnvironment hostEnvironment,
        IConfiguration configuration,
        HttpContext httpContext)
    {
        var publicBase = PublicBaseUrl(configuration, httpContext);
        var providers = registry.All
            .Select(adapter =>
            {
                var descriptor = adapter.Descriptor;
                return new PaymentProviderItemView(
                    descriptor.Code,
                    descriptor.Name,
                    descriptor.Description,
                    descriptor.CallbackPath,
                    publicBase + descriptor.CallbackPath,
                    descriptor.CallbackList
                        .Select(callback => new PaymentProviderCallbackView(
                            callback.Label,
                            callback.Path,
                            publicBase + callback.Path,
                            callback.Description))
                        .ToList(),
                    descriptor.CredentialFields
                        .Select(field => new PaymentProviderCredentialFieldView(
                            field.Key,
                            field.Label,
                            field.Description,
                            field.Secret,
                            field.Required,
                            field.MaxLength,
                            field.Multiline))
                        .ToList(),
                    descriptor.Methods
                        .Select(method => new PaymentProviderMethodView(
                            method.Code,
                            method.Label,
                            method.Banks
                                .Select(bank => new PaymentProviderBankView(bank.Code, bank.Label))
                                .ToList()))
                        .ToList());
            })
            .ToList();

        return Results.Ok(new PaymentProviderCatalogView(
            PaymentIntegrationStore.InstructionEnvironment(hostEnvironment),
            providers));
    }

    internal static async Task<IResult> List(
        Guid? legalEntityId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required for payment provider settings.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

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
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, body.LegalEntityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var adapter = registry.Require(body.Provider);
        var descriptor = adapter.Descriptor;
        var environment = PaymentEnvironments.Normalize(body.Environment);
        var existing = await database.PaymentProviderSettings
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Provider == descriptor.Code
                    && x.Environment == environment,
                cancellationToken);

        if (existing is not null)
        {
            request.RequireVersion(existing.Version);
        }

        var existingCredentials = ReadExistingCredentials(existing, adapter, protector);
        var submittedValues = new Dictionary<string, string>(StringComparer.Ordinal);
        var submitted = body.Credentials ?? [];

        foreach (var pair in submitted)
        {
            var field = descriptor.FindField(pair.Key)
                ?? throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    "The payment provider credential field is not supported.",
                    new Dictionary<string, string> { [$"credentials.{pair.Key}"] = "Unknown field." });

            if (!submittedValues.TryAdd(field.Key, pair.Value ?? ""))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    "The payment provider credential field is duplicated.",
                    new Dictionary<string, string> { [$"credentials.{field.Key}"] = "Duplicate field." });
            }
        }

        var credentials = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in descriptor.CredentialFields)
        {
            if (submittedValues.TryGetValue(field.Key, out var submittedValue)
                && !string.IsNullOrWhiteSpace(submittedValue))
            {
                credentials[field.Key] = PaymentProviderCredentials.ValidateField(field, submittedValue);
                continue;
            }

            if (existingCredentials.TryGetValue(field.Key, out var existingValue)
                && !string.IsNullOrWhiteSpace(existingValue))
            {
                credentials[field.Key] = PaymentProviderCredentials.ValidateField(field, existingValue);
                continue;
            }

            if (field.Required)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    $"{field.Label} is required.",
                    new Dictionary<string, string> { [$"credentials.{field.Key}"] = "Required." });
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
                LegalEntityId = body.LegalEntityId,
                Provider = descriptor.Code,
                Environment = environment,
                CredentialsProtected = PaymentProviderCredentials.Protect(protector, credentials),
                ProviderIdentifier = publicIdentity?.Identifier,
                ProviderAccount = publicIdentity?.Account,
                CredentialVersion = 1,
                IsActive = isActive,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 1,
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
                Version = existing.Version + 1,
            };
            database.Entry(existing).CurrentValues.SetValues(updated);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The payment provider settings were changed by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The payment provider settings were changed by another request.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }

        var view = View(updated, registry, protector);

        await auditTrail.Append(
            new AuditEntry(
                existing is null ? "accounting.payment_provider.created" : "accounting.payment_provider.updated",
                nameof(PaymentProviderSetting),
                updated.Id,
                updated.LegalEntityId,
                existingView,
                view,
                tenantId,
                session.UserId),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(view);
    }

    private static Dictionary<string, string> ReadExistingCredentials(
        PaymentProviderSetting? setting,
        IPaymentProviderAdapter adapter,
        PaymentSecretProtector protector)
    {
        if (setting is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            return new Dictionary<string, string>(
                PaymentProviderCredentials.Read(adapter, protector, setting),
                StringComparer.Ordinal);
        }
        catch (Rejection)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static bool CredentialsEqual(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out var value)
            && string.Equals(value, pair.Value, StringComparison.Ordinal));

    private static PaymentProviderSettingView View(
        PaymentProviderSetting setting,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector)
    {
        var adapter = registry.Find(setting.Provider);
        IReadOnlyList<string> configuredFields = [];

        if (adapter is not null)
        {
            try
            {
                var credentials = PaymentProviderCredentials.Read(adapter, protector, setting);
                configuredFields = adapter.Descriptor.CredentialFields
                    .Where(field => credentials.TryGetValue(field.Key, out var value)
                        && !string.IsNullOrWhiteSpace(value))
                    .Select(field => field.Key)
                    .ToList();
            }
            catch (Rejection)
            {
                configuredFields = [];
            }
        }

        return new PaymentProviderSettingView(
            setting.Id,
            setting.LegalEntityId,
            setting.Provider,
            setting.Environment,
            setting.IsActive,
            configuredFields,
            setting.CredentialVersion,
            setting.UpdatedAt,
            setting.Version);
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

        var request = httpContext.Request;
        return $"{request.Scheme}://{request.Host}".TrimEnd('/');
    }
}
