namespace ManufacturingWorks.Platform.Identity;

public static class RoleCatalog
{
    private const string PlatformOperator = "platform-operator";
    private const string TenantAdministrator = "tenant-admin";
    private const string Viewer = "viewer";

    private static readonly Dictionary<string, string[]> Roles = new(StringComparer.Ordinal)
    {
        [PlatformOperator] =
        [
            "platform.tenant.provision",
            "platform.tenant.read",
            "platform.audit.read",
        ],
        [TenantAdministrator] =
        [
            "masterdata.category.manage",
            "masterdata.item.manage",
            "masterdata.item.read",
            "masterdata.uom.manage",
            "platform.approval.configure",
            "platform.audit.read",
            "platform.integration.manage",
            "platform.role.assign",
            "platform.series.manage",
            "platform.settings.manage",
            "platform.structure.manage",
            "platform.tenant.read",
            "platform.user.manage",
            "inventory.adjust.approve",
            "inventory.adjust.manage",
            "inventory.reservation.manage",
            "inventory.stock.post",
            "inventory.stock.read",
            "inventory.transfer.manage",
            "masterdata.partner.manage",
            "masterdata.partner.read",
            "masterdata.payment-term.manage",
            "procurement.match.override",
            "procurement.order.approve",
            "procurement.order.manage",
            "procurement.read",
            "procurement.receipt.post",
            "procurement.requisition.manage",
            "procurement.return.manage",
            "manufacturing.definition.manage",
            "manufacturing.order.approve",
            "manufacturing.order.manage",
            "manufacturing.read",
            "accounting.account.manage",
            "accounting.journal.manage",
            "accounting.journal.post",
            "accounting.ledger.post",
            "accounting.invoice.match.override",
            "accounting.period.close",
            "accounting.period.reopen",
            "accounting.read",
            "accounting.subledger.manage",
            "quality.inspect",
            "quality.plan.manage",
            "quality.read",
            "sales.credit.override",
            "sales.delivery.manage",
            "sales.discount.override",
            "sales.order.approve",
            "sales.order.manage",
            "sales.read",
            "sales.return.manage",
            "reporting.view",
        ],
        [Viewer] =
        [
            "inventory.stock.read",
            "masterdata.item.read",
            "masterdata.partner.read",
            "manufacturing.read",
            "accounting.read",
            "platform.tenant.read",
            "procurement.read",
            "quality.read",
            "sales.read",
            "reporting.view",
        ],
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        [PlatformOperator] = "Platform operator",
        [TenantAdministrator] = "Tenant administrator",
        [Viewer] = "Viewer",
    };

    public static IReadOnlySet<string> AllPermissions { get; } =
        Roles.Values.SelectMany(permissions => permissions).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> RoleCodes { get; } =
        Roles.Keys.OrderBy(roleCode => roleCode, StringComparer.Ordinal).ToArray();

    public static bool Contains(string roleCode) => Roles.ContainsKey(roleCode);

    public static bool IsPlatformRole(string roleCode) => roleCode == PlatformOperator;

    public static bool Grants(string roleCode, string permission) =>
        Roles.TryGetValue(roleCode, out var permissions)
        && permissions.Contains(permission, StringComparer.Ordinal);

    public static string NameFor(string roleCode) => Names.GetValueOrDefault(roleCode, roleCode);

    public static IReadOnlyList<string> PermissionsFor(string roleCode) =>
        Roles.TryGetValue(roleCode, out var permissions) ? permissions : [];

    public static IReadOnlyList<string> PermissionsFor(IEnumerable<string> roleCodes) =>
        roleCodes
            .SelectMany(roleCode => PermissionsFor(roleCode))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();
}
