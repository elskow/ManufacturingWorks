using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Access;

internal sealed record RoleView(string Code, string Name, IReadOnlyList<string> Permissions);

internal sealed record RoleCatalogView(string CatalogVersion, IReadOnlyList<RoleView> Items);

internal sealed record PermissionView(string Key, string Resource, string Action);

internal sealed record PermissionCatalogView(string CatalogVersion, IReadOnlyList<PermissionView> Items);

internal static class CatalogEndpoints
{
    internal static class CreatePermission
    {
        internal static Task<IResult> Handle() =>
            throw new Rejection(
                RejectionCodes.PLATFORM_PERMISSION_CATALOG_READ_ONLY,
                "The permission catalog is defined by the release and cannot be extended.");
    }
    private const string CatalogVersion = "24.2";

    internal static class ListRoles
    {
        internal static async Task<IResult> Handle(
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.RoleAssign);

            if (!session.IsPlatformOperator)
            {
                await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.RoleAssign, session.RequiredTenantId, cancellationToken);
            }

            var items = RoleCatalog.RoleCodes
                .Select(roleCode => new RoleView(
                    roleCode,
                    RoleCatalog.NameFor(roleCode),
                    RoleCatalog.PermissionsFor(roleCode)))
                .ToList();

            return Results.Ok(new RoleCatalogView(CatalogVersion, items));
        }
    }

    internal static class ListPermissions
    {
        internal static async Task<IResult> Handle(
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.RoleAssign);

            if (!session.IsPlatformOperator)
            {
                await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.RoleAssign, session.RequiredTenantId, cancellationToken);
            }

            var items = RoleCatalog.AllPermissions
                .OrderBy(permission => permission, StringComparer.Ordinal)
                .Select(permission =>
                {
                    var separator = permission.IndexOf('.');
                    return new PermissionView(permission, permission[..separator], permission[(separator + 1)..]);
                })
                .ToList();

            return Results.Ok(new PermissionCatalogView(CatalogVersion, items));
        }
    }
}
