using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

public sealed record ApiKeyCreateRequest(string? Name, DateTimeOffset? ExpiresAt);

internal static partial class ServiceAccountEndpoints
{
    internal static async Task<IResult> ListKeys(
        Guid serviceAccountId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await IntegrationValidation.AuthorizeAsync(principal, authorizer, cancellationToken);
        var exists = await database.ServiceAccounts
            .AsNoTracking()
            .AnyAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken);

        if (!exists)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");
        }

        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.ApiKeys
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ServiceAccountId == serviceAccountId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<ApiKeyView>(items.Select(ApiKeyView.From).ToList(), page));
    }

    internal static async Task<IResult> CreateKey(
        Guid serviceAccountId,
        ApiKeyCreateRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await IntegrationValidation.AuthorizeAsync(principal, authorizer, cancellationToken);
        var account = await database.ServiceAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");

        if (account.Status != ServiceAccountStatuses.Active)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_REVOKED, "The service account is revoked.");
        }

        var now = DateTimeOffset.UtcNow;
        var name = ServiceAccountValidation.KeyName(request.Name);
        var expiresAt = ServiceAccountValidation.ExpiresAt(request.ExpiresAt, now);
        var generated = ServiceAccountValidation.NewKey();
        var key = new ApiKey
        {
            Id = generated.Id,
            TenantId = tenantId,
            ServiceAccountId = account.Id,
            Name = name,
            KeyPrefix = generated.Prefix,
            KeyHash = generated.Hash,
            ExpiresAt = expiresAt,
            CreatedAt = now,
            Version = 1
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"service-account-keys:{account.Id:N}"}, 0))",
            cancellationToken);

        var activeKeys = await database.ApiKeys
            .CountAsync(
                x => x.TenantId == tenantId
                    && x.ServiceAccountId == account.Id
                    && x.RevokedAt == null
                    && (x.ExpiresAt == null || x.ExpiresAt > now),
                cancellationToken);

        if (activeKeys >= ServiceAccountValidation.MaxActiveKeys)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_API_KEY_LIMIT_REACHED,
                $"A service account may have at most {ServiceAccountValidation.MaxActiveKeys} active API keys.",
                new Dictionary<string, string> { ["activeKeys"] = ServiceAccountValidation.MaxActiveKeys.ToString() });
        }

        database.ApiKeys.Add(key);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "api-key.created",
            "ApiKey",
            key.Id,
            null,
            new { key.ServiceAccountId, key.Name, key.KeyPrefix, key.ExpiresAt },
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(key.Version);

        return Results.Created(
            $"/api/v1/service-accounts/{account.Id}/api-keys",
            new ApiKeyCreatedView(ApiKeyView.From(key), generated.Secret, generated.Token));
    }

    internal static async Task<IResult> RevokeKey(
        Guid serviceAccountId,
        Guid apiKeyId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await IntegrationValidation.AuthorizeAsync(principal, authorizer, cancellationToken);
        var accountExists = await database.ServiceAccounts
            .AsNoTracking()
            .AnyAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken);

        if (!accountExists)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");
        }

        var key = await database.ApiKeys
            .FirstOrDefaultAsync(
                x => x.Id == apiKeyId && x.TenantId == tenantId && x.ServiceAccountId == serviceAccountId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_API_KEY_NOT_FOUND, "The API key does not exist.");

        var version = http.Request.RequireVersion(key.Version);

        if (key.RevokedAt is not null)
        {
            http.SetVersionHeader(key.Version);

            return Results.Ok(ApiKeyView.From(key));
        }

        var updated = key with
        {
            RevokedAt = DateTimeOffset.UtcNow,
            Version = version + 1
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Entry(key).CurrentValues.SetValues(updated);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "api-key.revoked",
            "ApiKey",
            key.Id,
            new { key.ServiceAccountId, key.KeyPrefix, key.Version, key.RevokedAt },
            new { updated.ServiceAccountId, updated.KeyPrefix, updated.Version, updated.RevokedAt },
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(ApiKeyView.From(updated));
    }

    internal static async Task<IResult> RotateKey(
        Guid serviceAccountId,
        Guid apiKeyId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await IntegrationValidation.AuthorizeAsync(principal, authorizer, cancellationToken);
        var account = await database.ServiceAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");

        if (account.Status != ServiceAccountStatuses.Active)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_REVOKED, "The service account is revoked.");
        }

        var oldKey = await database.ApiKeys
            .FirstOrDefaultAsync(
                x => x.Id == apiKeyId && x.TenantId == tenantId && x.ServiceAccountId == serviceAccountId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_API_KEY_NOT_FOUND, "The API key does not exist.");

        var version = http.Request.RequireVersion(oldKey.Version);
        var now = DateTimeOffset.UtcNow;

        if (oldKey.RevokedAt is not null || (oldKey.ExpiresAt is { } expiry && expiry <= now))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_API_KEY_INACTIVE,
                "Only an active API key can be rotated.");
        }

        var generated = ServiceAccountValidation.NewKey();
        var newKey = new ApiKey
        {
            Id = generated.Id,
            TenantId = tenantId,
            ServiceAccountId = account.Id,
            Name = oldKey.Name,
            KeyPrefix = generated.Prefix,
            KeyHash = generated.Hash,
            ExpiresAt = oldKey.ExpiresAt,
            CreatedAt = now,
            Version = 1
        };
        var updatedOldKey = oldKey with
        {
            RevokedAt = now,
            Version = version + 1
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"service-account-keys:{account.Id:N}"}, 0))",
            cancellationToken);

        var otherActiveKeys = await database.ApiKeys
            .CountAsync(
                x => x.TenantId == tenantId
                    && x.ServiceAccountId == account.Id
                    && x.Id != oldKey.Id
                    && x.RevokedAt == null
                    && (x.ExpiresAt == null || x.ExpiresAt > now),
                cancellationToken);

        if (otherActiveKeys >= ServiceAccountValidation.MaxActiveKeys)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_API_KEY_LIMIT_REACHED,
                $"A service account may have at most {ServiceAccountValidation.MaxActiveKeys} active API keys.",
                new Dictionary<string, string> { ["activeKeys"] = ServiceAccountValidation.MaxActiveKeys.ToString() });
        }

        database.Entry(oldKey).CurrentValues.SetValues(updatedOldKey);
        database.ApiKeys.Add(newKey);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "api-key.revoked",
            "ApiKey",
            oldKey.Id,
            new { oldKey.ServiceAccountId, oldKey.KeyPrefix, oldKey.Version, oldKey.RevokedAt },
            new
            {
                updatedOldKey.ServiceAccountId,
                updatedOldKey.KeyPrefix,
                updatedOldKey.Version,
                updatedOldKey.RevokedAt,
                rotatedTo = newKey.Id
            },
            cancellationToken);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "api-key.created",
            "ApiKey",
            newKey.Id,
            null,
            new { newKey.ServiceAccountId, newKey.Name, newKey.KeyPrefix, newKey.ExpiresAt, rotatedFrom = oldKey.Id },
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(newKey.Version);

        return Results.Ok(new ApiKeyRotatedView(
            ApiKeyView.From(newKey),
            generated.Secret,
            generated.Token,
            oldKey.Id));
    }
}
