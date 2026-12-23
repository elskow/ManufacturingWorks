using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

public sealed record ServiceAccountCreateRequest(
    string? Name,
    string? Description,
    string[]? Permissions,
    bool? AllLegalEntities,
    Guid[]? LegalEntityIds,
    string[]? AllowedIpRanges);

public sealed record ServiceAccountPatchRequest(
    string? Name,
    JsonElement Description,
    string[]? Permissions,
    bool? AllLegalEntities,
    Guid[]? LegalEntityIds,
    string[]? AllowedIpRanges);

internal static partial class ServiceAccountEndpoints
{
    internal static async Task<IResult> List(
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.ServiceAccounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<ServiceAccountView>(items.Select(ServiceAccountView.From).ToList(), page));
    }

    internal static async Task<IResult> Create(
        ServiceAccountCreateRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var name = ServiceAccountValidation.Name(request.Name);
        var description = ServiceAccountValidation.Description(request.Description);
        var permissions = ServiceAccountValidation.Permissions(request.Permissions);
        var allLegalEntities = request.AllLegalEntities
            ?? !(request.LegalEntityIds is { Length: > 0 });
        var legalEntityIds = await ServiceAccountValidation.LegalEntityIdsAsync(
            database,
            tenantId,
            request.LegalEntityIds,
            allLegalEntities,
            cancellationToken);
        var allowedIpRanges = ServiceAccountValidation.IpRanges(request.AllowedIpRanges);
        var now = DateTimeOffset.UtcNow;
        var account = new ServiceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = name,
            Description = description,
            Status = ServiceAccountStatuses.Active,
            Permissions = permissions,
            AllLegalEntities = allLegalEntities,
            LegalEntityIds = legalEntityIds,
            AllowedIpRanges = allowedIpRanges,
            CreatedAt = now,
            UpdatedAt = now,
            Version = 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"service-accounts:{tenantId:N}"}, 0))",
            cancellationToken);

        var existing = await database.ServiceAccounts
            .CountAsync(x => x.TenantId == tenantId, cancellationToken);

        if (existing >= ServiceAccountValidation.MaxServiceAccounts)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SERVICE_ACCOUNT_LIMIT_REACHED,
                $"A tenant may have at most {ServiceAccountValidation.MaxServiceAccounts} service accounts.",
                new Dictionary<string, string> { ["serviceAccounts"] = ServiceAccountValidation.MaxServiceAccounts.ToString() });
        }

        database.ServiceAccounts.Add(account);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "service-account.created",
            "ServiceAccount",
            account.Id,
            null,
            account,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(account.Version);

        return Results.Created($"/api/v1/service-accounts/{account.Id}", ServiceAccountView.From(account));
    }

    internal static async Task<IResult> Get(
        Guid serviceAccountId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var account = await database.ServiceAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");

        http.SetVersionHeader(account.Version);

        return Results.Ok(ServiceAccountView.From(account));
    }

    internal static async Task<IResult> Patch(
        Guid serviceAccountId,
        ServiceAccountPatchRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var account = await database.ServiceAccounts
            .FirstOrDefaultAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");

        var version = http.Request.RequireVersion(account.Version);
        var name = request.Name is null ? account.Name : ServiceAccountValidation.Name(request.Name);
        var (descriptionPresent, descriptionValue) = ServiceAccountValidation.OptionalDescription(request.Description);
        var description = descriptionPresent ? descriptionValue : account.Description;
        var permissions = request.Permissions is null
            ? account.Permissions
            : ServiceAccountValidation.Permissions(request.Permissions);
        var allLegalEntities = request.AllLegalEntities
            ?? (request.LegalEntityIds is { Length: > 0 } ? false : account.AllLegalEntities);
        var legalEntityIds = await ServiceAccountValidation.LegalEntityIdsAsync(
            database,
            tenantId,
            allLegalEntities
                ? request.LegalEntityIds ?? []
                : request.LegalEntityIds ?? account.LegalEntityIds,
            allLegalEntities,
            cancellationToken);
        var allowedIpRanges = request.AllowedIpRanges is null
            ? account.AllowedIpRanges
            : ServiceAccountValidation.IpRanges(request.AllowedIpRanges);

        if (name == account.Name
            && description == account.Description
            && allLegalEntities == account.AllLegalEntities
            && permissions.SequenceEqual(account.Permissions, StringComparer.Ordinal)
            && legalEntityIds.SequenceEqual(account.LegalEntityIds)
            && allowedIpRanges.SequenceEqual(account.AllowedIpRanges, StringComparer.Ordinal))
        {
            http.SetVersionHeader(account.Version);

            return Results.Ok(ServiceAccountView.From(account));
        }

        var updated = account with
        {
            Name = name,
            Description = description,
            Permissions = permissions,
            AllLegalEntities = allLegalEntities,
            LegalEntityIds = legalEntityIds,
            AllowedIpRanges = allowedIpRanges,
            UpdatedAt = DateTimeOffset.UtcNow,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Entry(account).CurrentValues.SetValues(updated);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "service-account.updated",
            "ServiceAccount",
            account.Id,
            account,
            updated,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(ServiceAccountView.From(updated));
    }

    internal static async Task<IResult> Revoke(
        Guid serviceAccountId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var account = await database.ServiceAccounts
            .FirstOrDefaultAsync(x => x.Id == serviceAccountId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND, "The service account does not exist.");

        var version = http.Request.RequireVersion(account.Version);

        if (account.Status == ServiceAccountStatuses.Revoked)
        {
            http.SetVersionHeader(account.Version);

            return Results.Ok(ServiceAccountView.From(account));
        }

        var now = DateTimeOffset.UtcNow;
        var updated = account with
        {
            Status = ServiceAccountStatuses.Revoked,
            UpdatedAt = now,
            Version = version + 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Entry(account).CurrentValues.SetValues(updated);
        var revokedKeyCount = await database.ApiKeys
            .Where(x => x.TenantId == tenantId && x.ServiceAccountId == serviceAccountId && x.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.RevokedAt, now)
                    .SetProperty(x => x.Version, x => x.Version + 1),
                cancellationToken);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "service-account.revoked",
            "ServiceAccount",
            account.Id,
            new { account.Status, account.Version },
            new { updated.Status, updated.Version, revokedKeyCount },
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(ServiceAccountView.From(updated));
    }

    private static async Task<(SessionIdentity Session, Guid TenantId)> AuthorizeAsync(
        ClaimsPrincipal principal,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ServiceAccountValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(ServiceAccountValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        return (session, tenantId);
    }
}
