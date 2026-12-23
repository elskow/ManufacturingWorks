using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal static class IntegrationExternalReferenceEndpoints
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
        var query = database.IntegrationExternalReferences
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (IntegrationValidation.QueryString(request, "module") is { } module)
        {
            query = query.Where(x => x.Module == module);
        }

        if (IntegrationValidation.QueryString(request, "entityType") is { } entityType)
        {
            query = query.Where(x => x.EntityType == entityType);
        }

        if (IntegrationValidation.QueryGuid(request, "entityId") is { } entityId)
        {
            query = query.Where(x => x.EntityId == entityId);
        }

        if (IntegrationValidation.QueryString(request, "externalSystem") is { } externalSystem)
        {
            query = query.Where(x => x.ExternalSystem == externalSystem);
        }

        if (IntegrationValidation.QueryString(request, "externalId") is { } externalId)
        {
            query = query.Where(x => x.ExternalId == externalId);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<IntegrationExternalReferenceView>(
            items.Select(IntegrationExternalReferenceView.From).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid referenceId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var reference = await database.IntegrationExternalReferences
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == referenceId && x.TenantId == tenantId, cancellationToken)
            ?? throw NotFound();

        http.SetVersionHeader(reference.Version);

        return Results.Ok(IntegrationExternalReferenceView.From(reference));
    }

    internal static async Task<IResult> Resolve(
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpRequest request,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var externalSystem = RequiredQuery(request, "externalSystem", IntegrationValidation.MaxExternalSystemLength);
        var entityType = RequiredQuery(request, "entityType", IntegrationValidation.MaxEntityTypeLength);
        var externalId = RequiredQuery(request, "externalId", IntegrationValidation.MaxExternalIdLength);
        var module = IntegrationValidation.QueryString(request, "module") is { } requestedModule
            ? IntegrationValidation.Required(
                requestedModule,
                "module",
                IntegrationValidation.MaxModuleLength,
                RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID)
            : null;

        var query = database.IntegrationExternalReferences
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ExternalSystem == externalSystem
                && x.EntityType == entityType
                && x.ExternalId == externalId);

        if (module is not null)
        {
            query = query.Where(x => x.Module == module);
        }

        var matches = await query.Take(2).ToListAsync(cancellationToken);

        if (matches.Count == 0)
        {
            throw NotFound();
        }

        if (matches.Count > 1)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_AMBIGUOUS,
                "More than one module maps this external reference; supply module to resolve it.");
        }

        var reference = matches[0];
        http.SetVersionHeader(reference.Version);

        return Results.Ok(IntegrationExternalReferenceView.From(reference));
    }

    internal static async Task<IResult> Upsert(
        IntegrationExternalReferenceUpsertRequest request,
        ClaimsPrincipal principal,
        IScopeAuthorizer authorizer,
        IExternalReferenceRegistry registry,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var reference = await registry.UpsertAsync(
            tenantId,
            request.Module ?? "",
            request.EntityType ?? "",
            request.EntityId ?? Guid.Empty,
            request.ExternalSystem ?? "",
            request.ExternalId ?? "",
            cancellationToken);
        http.SetVersionHeader(reference.Version);

        return Results.Ok(IntegrationExternalReferenceView.From(reference));
    }

    private static async Task<(SessionIdentity Session, Guid TenantId)> AuthorizeAsync(
        ClaimsPrincipal principal,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(IntegrationValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(IntegrationValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);
        return (session, tenantId);
    }

    private static string RequiredQuery(HttpRequest request, string field, int maxLength) =>
        IntegrationValidation.Required(
            IntegrationValidation.QueryString(request, field),
            field,
            maxLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);

    private static Rejection NotFound() =>
        new(RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_NOT_FOUND, "The external reference does not exist.");
}
