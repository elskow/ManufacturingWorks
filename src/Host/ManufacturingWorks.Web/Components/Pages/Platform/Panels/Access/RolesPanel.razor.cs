using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Access;

public partial class RolesPanel
{
    private static readonly string[] ModuleOrder =
    [
        "platform",
        "masterdata",
        "inventory",
        "procurement",
        "manufacturing",
        "accounting",
        "quality",
        "sales",
        "reporting",
    ];

    private static readonly IReadOnlyDictionary<string, string> PermissionLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["platform.tenant.provision"] = "Provision tenants",
            ["platform.tenant.read"] = "View tenant details",
            ["platform.audit.read"] = "View audit log",
            ["platform.approval.configure"] = "Configure approvals",
            ["platform.integration.manage"] = "Manage integrations",
            ["platform.role.assign"] = "Assign roles",
            ["platform.series.manage"] = "Manage number series",
            ["platform.settings.manage"] = "Manage tenant settings",
            ["platform.structure.manage"] = "Manage organization structure",
            ["platform.user.manage"] = "Manage users and access",
            ["masterdata.category.manage"] = "Manage item categories",
            ["masterdata.item.manage"] = "Manage items",
            ["masterdata.item.read"] = "View items",
            ["masterdata.uom.manage"] = "Manage units of measure",
            ["masterdata.partner.manage"] = "Manage business partners",
            ["masterdata.partner.read"] = "View business partners",
            ["masterdata.payment-term.manage"] = "Manage payment terms",
            ["inventory.adjust.approve"] = "Approve stock adjustments",
            ["inventory.adjust.manage"] = "Manage stock adjustments",
            ["inventory.reservation.manage"] = "Manage stock reservations",
            ["inventory.stock.post"] = "Post stock movements",
            ["inventory.stock.read"] = "View stock",
            ["inventory.transfer.manage"] = "Manage stock transfers",
            ["procurement.order.approve"] = "Approve purchase orders",
            ["procurement.order.manage"] = "Manage purchase orders",
            ["procurement.match.override"] = "Override purchase match exceptions",
            ["procurement.read"] = "View purchasing",
            ["procurement.receipt.post"] = "Post goods receipts",
            ["procurement.requisition.approve"] = "Approve purchase requisitions",
            ["procurement.requisition.manage"] = "Manage purchase requisitions",
            ["procurement.return.manage"] = "Manage purchase returns",
            ["manufacturing.definition.manage"] = "Manage production definitions",
            ["manufacturing.order.approve"] = "Approve production orders",
            ["manufacturing.order.manage"] = "Manage production orders",
            ["manufacturing.operation.override"] = "Override operation sequence, quantity, and output limits",
            ["manufacturing.planning.run"] = "Run material planning",
            ["manufacturing.read"] = "View manufacturing",
            ["accounting.account.manage"] = "Manage chart of accounts",
            ["accounting.journal.manage"] = "Manage journals",
            ["accounting.journal.post"] = "Post journals",
            ["accounting.ledger.post"] = "Post to ledger",
            ["accounting.invoice.match.override"] = "Override invoice matching",
            ["accounting.period.close"] = "Close fiscal periods",
            ["accounting.period.reopen"] = "Reopen fiscal periods",
            ["accounting.read"] = "View accounting",
            ["accounting.subledger.manage"] = "Manage subledgers",
            ["quality.capa.manage"] = "Manage corrective actions",
            ["quality.disposition.decide"] = "Decide quality dispositions",
            ["quality.equipment.manage"] = "Manage measuring equipment and calibrations",
            ["quality.history.read"] = "View quality history",
            ["quality.inspect"] = "Perform quality inspections",
            ["quality.inspection.record"] = "Record quality inspections",
            ["quality.nonconformance.record"] = "Record nonconformances",
            ["quality.plan.manage"] = "Manage quality plans",
            ["quality.read"] = "View quality",
            ["sales.credit.override"] = "Override sales credit blocks",
            ["sales.delivery.manage"] = "Manage deliveries",
            ["sales.discount.override"] = "Override sales discounts",
            ["sales.order.manage"] = "Manage sales orders",
            ["sales.read"] = "View sales",
            ["sales.return.manage"] = "Manage sales returns",
            ["reporting.view"] = "View reports",
        };

    [Parameter] public IEnumerable<Role> TenantRoles { get; set; } = [];

    [Parameter] public List<Membership> Memberships { get; set; } = [];

    [Parameter] public bool Loading { get; set; }

    private int RoleMemberCount(string roleCode) =>
        Memberships.Count(membership => membership.Roles.Any(role => string.Equals(role, roleCode, StringComparison.OrdinalIgnoreCase)));

    private static string RoleSummary(Role role)
    {
        if (role.Permissions.Count == 0)
        {
            return UiText.T("No permissions assigned.");
        }

        var groups = PermissionGroups(role);
        var permissions = role.Permissions.Count == 1 ? UiText.T("1 permission") : UiText.T("{0} permissions", role.Permissions.Count);
        var areas = groups.Count == 1 ? UiText.T("1 area") : UiText.T("{0} areas", groups.Count);
        return UiText.T("Tenant-wide access with {0} across {1}.", permissions, areas);
    }

    private static IReadOnlyList<PermissionGroup> PermissionGroups(Role role) =>
        role.Permissions
            .GroupBy(permission => permission.Split('.')[0], StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => ModuleRank(group.Key))
            .ThenBy(group => ModuleLabel(group.Key), StringComparer.Ordinal)
            .Select(group => new PermissionGroup(ModuleLabel(group.Key), group.Count()))
            .ToArray();

    private static int ModuleRank(string module)
    {
        var index = Array.FindIndex(ModuleOrder, candidate => string.Equals(candidate, module, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? ModuleOrder.Length : index;
    }

    private static string ModuleLabel(string module) => module.ToLowerInvariant() switch
    {
        "platform" => UiText.T("Platform"),
        "masterdata" => UiText.T("Master data"),
        "inventory" => UiText.T("Inventory"),
        "procurement" => UiText.T("Purchasing"),
        "manufacturing" => UiText.T("Manufacturing"),
        "accounting" => UiText.T("Accounting"),
        "quality" => UiText.T("Quality"),
        "sales" => UiText.T("Sales"),
        "reporting" => UiText.T("Reporting"),
        _ => Display.Label(module)
    };

    private static string PermissionLabel(string permission)
    {
        if (PermissionLabels.TryGetValue(permission, out var label))
        {
            return UiText.T(label);
        }

        var parts = permission.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return Display.Label(permission);
        }

        var verb = parts[^1].ToLowerInvariant() switch
        {
            "read" or "view" => UiText.T("View"),
            "manage" => UiText.T("Manage"),
            "approve" => UiText.T("Approve"),
            "post" => UiText.T("Post"),
            "configure" => UiText.T("Configure"),
            "assign" => UiText.T("Assign"),
            "inspect" => UiText.T("Inspect"),
            "provision" => UiText.T("Provision"),
            "override" => UiText.T("Override"),
            _ => Display.Label(parts[^1])
        };
        var subject = string.Join(' ', parts[..^1].Select(part => Display.Label(part).ToLowerInvariant()));
        return $"{verb} {subject}";
    }

    private sealed record PermissionGroup(string Label, int Count);
}
