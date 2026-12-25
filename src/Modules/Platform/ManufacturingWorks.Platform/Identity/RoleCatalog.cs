namespace ManufacturingWorks.Platform.Identity;

public static class RoleCatalog
{
    private const string PlatformOperator = "platform-operator";
    private const string TenantAdministrator = "tenant-admin";
    private const string Viewer = "viewer";

    private static readonly Dictionary<string, string[]> Roles = BuildRoles();

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        [PlatformOperator] = "Platform operator",
        [TenantAdministrator] = "Tenant administrator",
        [Viewer] = "Viewer",
        ["procurement-buyer"] = "Procurement buyer",
        ["procurement-manager"] = "Procurement manager",
        ["production-planner"] = "Production planner",
        ["shop-floor"] = "Shop floor",
        ["quality-inspector"] = "Quality inspector",
        ["quality-manager"] = "Quality manager",
        ["sales-representative"] = "Sales representative",
        ["sales-manager"] = "Sales manager",
        ["accountant"] = "Accountant",
        ["controller"] = "Controller"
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

    private static Dictionary<string, string[]> BuildRoles()
    {
        var roles = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [PlatformOperator] =
            [
                PlatformPermissions.TenantProvision,
                PlatformPermissions.TenantRead,
                PlatformPermissions.TenantExport,
                PlatformPermissions.AuditRead
            ],
            [Viewer] =
            [
                "inventory.stock.read",
                "masterdata.item.read",
                "masterdata.partner.read",
                "manufacturing.read",
                "accounting.read",
                PlatformPermissions.TenantRead,
                "procurement.read",
                "quality.read",
                "sales.read",
                "reporting.view"
            ],
            ["procurement-buyer"] =
            [
                "masterdata.payment-term.read",
                "accounting.read",
                "masterdata.item.read",
                "masterdata.partner.read",
                PlatformPermissions.TenantRead,
                "procurement.read",
                "procurement.requisition.manage",
                "procurement.order.manage",
                "procurement.po.amend",
                "procurement.receipt.post",
                "procurement.return.manage"
            ],
            ["procurement-manager"] =
            [
                "masterdata.payment-term.read",
                "accounting.read",
                "masterdata.item.read",
                "masterdata.partner.read",
                PlatformPermissions.TenantRead,
                "procurement.read",
                "procurement.requisition.manage",
                PlatformPermissions.ProcurementRequisitionApprove,
                "procurement.order.manage",
                "procurement.po.amend",
                "procurement.order.approve",
                "procurement.po.waive",
                "procurement.receipt.post",
                "procurement.return.manage",
                "procurement.match.override"
            ],
            ["production-planner"] =
            [
                "manufacturing.bom.manage",
                "manufacturing.formula.manage",
                "manufacturing.routing.manage",
                "manufacturing.read",
                "manufacturing.planning.run",
                "manufacturing.order.create",
                "manufacturing.order.manage",
                "manufacturing.order.release",
                "manufacturing.order.complete",
                "manufacturing.order.cancel",
                "manufacturing.material.request",
                "manufacturing.operation.override"
            ],
            ["shop-floor"] =
            [
                "manufacturing.read",
                "manufacturing.order.manage",
                "manufacturing.material.request",
                "manufacturing.consumption.record",
                "manufacturing.progress.record",
                "manufacturing.order.complete"
            ],
            ["quality-inspector"] =
            [
                "quality.read",
                "quality.inspect",
                "quality.inspection.record",
                "quality.equipment.manage",
                "quality.nonconformance.record",
                "quality.history.read"
            ],
            ["quality-manager"] =
            [
                "quality.read",
                "quality.inspect",
                "quality.inspection.record",
                "quality.nonconformance.record",
                "quality.plan.manage",
                "quality.disposition.decide",
                "quality.equipment.manage",
                "quality.capa.manage",
                "quality.certificate.issue",
                "quality.history.read"
            ],
            ["sales-representative"] =
            [
                "masterdata.payment-term.read",
                "sales.read",
                "sales.order.manage",
                "sales.delivery.manage",
                "sales.return.manage"
            ],
            ["sales-manager"] =
            [
                "masterdata.payment-term.read",
                "sales.read",
                "sales.order.manage",
                "sales.discount.override",
                "sales.credit.override",
                "sales.delivery.manage",
                "sales.return.manage"
            ],
            ["accountant"] =
            [
                "masterdata.payment-term.read",
                "accounting.read",
                "accounting.journal.manage",
                "accounting.subledger.manage",
                "accounting.tax.submit",
                "accounting.ledger.post",
                "manufacturing.read",
                "manufacturing.order.close",
                "reporting.view"
            ],
            ["controller"] =
            [
                "masterdata.payment-term.read",
                "accounting.read",
                "manufacturing.read",
                "manufacturing.order.close",
                "accounting.journal.manage",
                "accounting.journal.post",
                "accounting.account.manage",
                "accounting.subledger.manage",
                "accounting.tax.submit",
                "accounting.ledger.post",
                "accounting.invoice.match.override",
                "accounting.period.close",
                "accounting.period.reopen",
                "reporting.view"
            ]
        };

        var tenantPermissions = roles
            .Where(pair => pair.Key != PlatformOperator)
            .SelectMany(pair => pair.Value)
            .Concat(
            [
                "masterdata.category.manage",
                "masterdata.item.manage",
                "masterdata.uom.manage",
                "masterdata.partner.manage",
                "masterdata.payment-term.manage",
                "masterdata.payment-term.read",
                PlatformPermissions.ApprovalConfigure,
                PlatformPermissions.AuditRead,
                PlatformPermissions.IntegrationManage,
                PlatformPermissions.RoleAssign,
                PlatformPermissions.RoleRead,
                PlatformPermissions.SeriesManage,
                PlatformPermissions.SettingsManage,
                PlatformPermissions.StructureManage,
                PlatformPermissions.TenantExport,
                PlatformPermissions.TenantRead,
                PlatformPermissions.UserManage,
                PlatformPermissions.InventoryAdjustApprove,
                "inventory.adjust.manage",
                "inventory.reservation.manage",
                "inventory.stock.post",
                "inventory.transfer.manage",
                "manufacturing.bom.manage",
                "manufacturing.formula.manage",
                "manufacturing.routing.manage",
                "manufacturing.order.approve",
                "manufacturing.order.close",
                "manufacturing.order.cancel",
                "manufacturing.consumption.override",
                "manufacturing.operation.override",
                "procurement.match.override",
                "quality.plan.manage",
                "quality.disposition.decide",
                "quality.equipment.manage",
                "accounting.invoice.match.override",
                "accounting.tax.submit"
            ])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();

        roles[TenantAdministrator] = tenantPermissions;
        return roles;
    }
}
