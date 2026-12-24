using Blazicons;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Services;

public sealed record AppLink(string LabelKey, string Href, string? Permission = null, bool Exact = false)
{
    public string Label => AppCatalog.LabelText(LabelKey);
}

public sealed record AppSection(string LabelKey, IReadOnlyList<AppLink> Links)
{
    public string Label => AppCatalog.LabelText(LabelKey);
}

public sealed record AppSpace(string LabelKey, IReadOnlyList<WorkspaceApp> Apps)
{
    public string Label => AppCatalog.LabelText(LabelKey);
}

public sealed record WorkspaceApp(
    string Key,
    string NameKey,
    string DescriptionKey,
    string Href,
    SvgIcon Icon,
    string? Permission,
    IReadOnlyList<AppSection> Sections)
{
    public string Name => AppCatalog.LabelText(NameKey);
    public string Description => AppCatalog.LabelText(DescriptionKey);
}

public static class AppCatalog
{
    internal static string LabelText(string key) =>
        UiText.Resolve(key) ?? key;
    public static IReadOnlyList<WorkspaceApp> All { get; } =
    [
        new(
            "home",
            "Home",
            "Workspace overview and the apps available to you.",
            "/",
            Lucide.House,
            null,
            []),

        new(
            "flow",
            "Flow",
            "Move sales, purchasing, and production work forward on one board.",
            "/flow",
            Lucide.Kanban,
            null,
            [
                new("Processes", [
                    new("Order to cash", "/flow/order-to-cash"),
                    new("Procure to pay", "/flow/procure-to-pay"),
                    new("Plan to produce", "/flow/plan-to-produce")
                ])
            ]),

        new(
            "masterdata",
            "Master Data",
            "Items, partners, units of measure, and conversions.",
            "/items",
            Lucide.Database,
            null,
            [
                new("Catalog", [
                    new("Items", "/items", "masterdata.item.read"),
                    new("Item categories", "/categories", "masterdata.item.read"),
                    new("Price lists", "/price-lists", "masterdata.item.read"),
                    new("Supplier item prices", "/supplier-prices", "masterdata.item.read"),
                    new("Currencies", "/currencies", "masterdata.item.read"),
                    new("Units of measure", "/units", "masterdata.uom.manage"),
                    new("Conversions", "/units/conversions", "masterdata.uom.manage")
                ]),
                new("Partners", [
                    new("Business partners", "/partners", "masterdata.partner.read")
                ])
            ]),

        new(
            "inventory",
            "Inventory",
            "Stock, reservations, adjustments, transfers, and the ledger.",
            "/stock",
            Lucide.Boxes,
            "inventory.stock.read",
            [
                new("Stock", [
                    new("Overview", "/stock", Exact: true),
                    new("Availability", "/stock/availability"),
                    new("Balances", "/stock/balances"),
                    new("Ledger", "/stock/ledger"),
                    new("Cost layers", "/stock/cost-layers", "inventory.stock.read")
                ]),
                new("Operations", [
                    new("Adjustments", "/stock/adjustments"),
                    new("Cycle counts", "/stock/cycle-counts"),
                    new("Transfers", "/stock/transfers"),
                    new("Stock moves", "/stock/moves"),
                    new("Reservations", "/stock/reservations"),
                    new("Pick tasks", "/stock/pick-tasks"),
                    new("Postings", "/stock/postings"),
                    new("Reconciliation", "/stock/reconciliation"),
                    new("Inventory settings", "/stock/settings")
                ])
            ]),

        new(
            "procurement",
            "Procurement",
            "Requisitions, quotations, purchase orders, receipts, and returns.",
            "/procurement",
            Lucide.ShoppingCart,
            "procurement.read",
            [
                new("Purchasing", [
                    new("Overview", "/procurement", Exact: true),
                    new("Requisitions", "/procurement/requisitions"),
                    new("Requests for quotation", "/procurement/rfqs"),
                    new("Purchase orders", "/procurement/orders"),
                    new("Supplier invoice matching", "/procurement/matching"),
                    new("Procurement settings", "/procurement/settings")
                ]),
                new("Receiving", [
                    new("Goods receipts", "/procurement/receipts"),
                    new("Purchase returns", "/procurement/returns"),
                    new("Supplier performance", "/procurement/supplier-performance")
                ])
            ]),

        new(
            "manufacturing",
            "Manufacturing",
            "Definitions, work centers, production orders, and material planning.",
            "/manufacturing",
            Lucide.Factory,
            "manufacturing.read",
            [
                new("Production", [
                    new("Overview", "/manufacturing", Exact: true),
                    new("Production definitions", "/manufacturing/definitions"),
                    new("Work centers", "/manufacturing/work-centers"),
                    new("Production orders", "/manufacturing/orders")
                ]),
                new("Planning", [
                    new("Material planning", "/manufacturing/material-planning")
                ])
            ]),

        new(
            "sales",
            "Sales",
            "Quotations, orders, deliveries, returns, and invoice requests.",
            "/sales",
            Lucide.Tag,
            "sales.read",
            [
                new("Selling", [
                    new("Overview", "/sales", Exact: true),
                    new("Quotations", "/sales/quotations"),
                    new("Sales orders", "/sales/orders"),
                    new("Compose order", "/sales/compose", "sales.order.manage")
                ]),
                new("Fulfillment", [
                    new("Deliveries", "/sales/deliveries"),
                    new("Returns", "/sales/returns"),
                    new("Invoice requests", "/sales/invoices")
                ])
            ]),

        new(
            "quality",
            "Quality",
            "Inspection plans, inspections, certificates of analysis, nonconformances, and corrective actions.",
            "/quality",
            Lucide.CircleCheck,
            "quality.read",
            [
                new("Quality", [
                    new("Overview", "/quality", Exact: true),
                    new("Inspection plans", "/quality/plans"),
                    new("Inspections", "/quality/inspections"),
                    new("Certificates", "/quality/certificates"),
                    new("Measuring equipment", "/quality/equipment"),
                    new("Quality gates", "/quality/gates", "quality.read")
                ]),
                new("Resolution", [
                    new("Nonconformances", "/quality/nonconformances"),
                    new("Reason codes", "/quality/reason-codes"),
                    new("Corrective actions", "/quality/corrective-actions")
                ])
            ]),

        new(
            "accounting",
            "Accounting",
            "Chart of accounts, posting rules, periods, journals, and subledgers.",
            "/accounting",
            Lucide.Book,
            "accounting.read",
            [
                new("Ledger", [
                    new("Overview", "/accounting", Exact: true),
                    new("Chart of accounts", "/accounting/accounts"),
                    new("Posting rules", "/accounting/posting-rules"),
                    new("Fiscal periods", "/accounting/periods"),
                    new("Journal entries", "/accounting/journals")
                ]),
                new("Subledgers", [
                    new("Customer invoices", "/accounting/customer-invoices"),
                    new("Tax invoices", "/accounting/tax-invoices"),
                    new("Customer credit notes", "/accounting/customer-credit-notes"),
                    new("Supplier invoices", "/accounting/supplier-invoices"),
                    new("Supplier notes", "/accounting/supplier-notes"),
                    new("Supplier payments", "/accounting/supplier-payments"),
                    new("Customer receipts", "/accounting/customer-receipts"),
                    new("Online payments", "/accounting/payment-instructions"),
                    new("Bank statements", "/accounting/bank-statements"),
                    new("Fixed assets", "/accounting/fixed-assets")
                ]),
                new("Configuration", [
                    new("Tax codes", "/tax", "accounting.subledger.manage")
                ])
            ]),

        new(
            "reports",
            "Reports",
            "Operational and financial reports with scope and freshness.",
            "/reports",
            Lucide.ChartColumn,
            "reporting.view",
            [
                new("Reports", [
                    new("Overview", "/reports", Exact: true)
                ])
            ]),

        new(
            "administration",
            "Administration",
            "Structure, access, audit, and platform settings.",
            "/structure",
            Lucide.Settings,
            null,
            [
                new("Organization", [
                    new("Overview", "/structure", "platform.structure.manage", Exact: true),
                    new("Legal entities", "/structure/entities", "platform.structure.manage"),
                    new("Facilities", "/structure/facilities", "platform.structure.manage"),
                    new("Warehouses", "/structure/warehouses", "platform.structure.manage"),
                    new("Storage locations", "/structure/locations", "platform.structure.manage"),
                    new("Departments", "/structure/departments", "platform.structure.manage")
                ]),
                new("Governance", [
                    new("Approvals", "/platform/approvals"),
                    new("Approval configurations", "/platform/approval-configurations", "platform.approval.configure"),
                    new("Document series", "/platform/document-series", "platform.series.manage"),
                    new("Access", "/access", "platform.user.manage"),
                    new("Audit", "/audit", "platform.audit.read"),
                    new("Integrations", "/integrations", "platform.integration.manage"),
                    new("Security", "/platform/security"),
                    new("Tenant settings", "/platform/settings", "platform.settings.manage")
                ])
            ])
    ];

    public static string TitleFor(string appKey, string? section)
    {
        var app = All.FirstOrDefault(candidate => string.Equals(candidate.Key, appKey, StringComparison.OrdinalIgnoreCase));

        if (app is null)
        {
            return "ManufacturingWorks";
        }

        var heading = HeadingFor(app, section);

        return string.Equals(heading, app.Name, StringComparison.Ordinal)
            ? app.Name
            : $"{app.Name} · {heading}";
    }

    public static string HeadingFor(string appKey, string? section)
    {
        var app = All.FirstOrDefault(candidate => string.Equals(candidate.Key, appKey, StringComparison.OrdinalIgnoreCase));

        return app is null ? "ManufacturingWorks" : HeadingFor(app, section);
    }

    private static string HeadingFor(WorkspaceApp app, string? section)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            return app.Name;
        }

        var link = app.Sections
            .SelectMany(sectionGroup => sectionGroup.Links)
            .FirstOrDefault(candidate => string.Equals(
                PathOf(candidate.Href).Split('/').LastOrDefault(),
                section,
                StringComparison.OrdinalIgnoreCase));

        return link?.Label ?? app.Name;
    }

    public static IReadOnlyList<WorkspaceApp> VisibleFor(SessionStore session) =>
        All.Where(
            app => app.Key == "home"
            ||
            (Permitted(app.Permission, session) && SectionsFor(app, session).Count > 0)
        ).ToArray();

    private static readonly string[] SpaceOrder =
    [
        "My work",
        "Operations",
        "Commercial",
        "Finance",
        "Foundation"
    ];

    public static string SpaceFor(string appKey) => appKey switch
    {
        "home" or "flow" => "My work",
        "inventory" or "procurement" or "manufacturing" or "quality" => "Operations",
        "sales" => "Commercial",
        "accounting" or "reports" => "Finance",
        "masterdata" or "administration" => "Foundation",
        _ => "Operations"
    };

    public static SvgIcon IconForSpace(string spaceKey) => spaceKey switch
    {
        "My work" => Lucide.House,
        "Operations" => Lucide.Factory,
        "Commercial" => Lucide.Tag,
        "Finance" => Lucide.Book,
        "Foundation" => Lucide.Database,
        "Pinned" => Lucide.Star,
        _ => Lucide.Grid2x2
    };

    public static SvgIcon IconForSection(string appKey, string sectionKey) => (appKey, sectionKey) switch
    {
        ("flow", "Processes") => Lucide.Kanban,
        ("masterdata", "Catalog") => Lucide.Database,
        ("masterdata", "Partners") => Lucide.Users,
        ("inventory", "Stock") => Lucide.Boxes,
        ("inventory", "Operations") => Lucide.SlidersHorizontal,
        ("procurement", "Purchasing") => Lucide.ShoppingCart,
        ("procurement", "Receiving") => Lucide.Inbox,
        ("manufacturing", "Production") => Lucide.Factory,
        ("manufacturing", "Planning") => Lucide.Timeline,
        ("sales", "Selling") => Lucide.Tag,
        ("sales", "Fulfillment") => Lucide.Truck,
        ("quality", "Quality") => Lucide.CircleCheck,
        ("quality", "Resolution") => Lucide.TriangleExclamationPoint,
        ("accounting", "Ledger") => Lucide.Book,
        ("accounting", "Subledgers") => Lucide.Receipt,
        ("accounting", "Configuration") => Lucide.Settings,
        ("administration", "Organization") => Lucide.Building,
        ("administration", "Governance") => Lucide.Shield,
        ("reports", "Reports") => Lucide.ChartColumn,
        _ => Lucide.Grid2x2
    };

    public static IReadOnlyList<AppSpace> SpacesFor(IEnumerable<WorkspaceApp> apps)
    {
        var visible = apps.ToArray();

        return SpaceOrder
            .Select(space => new AppSpace(
                space,
                visible.Where(
                    app => string.Equals(SpaceFor(app.Key), space, StringComparison.Ordinal)
                ).ToArray()))
            .Where(space => space.Apps.Count > 0)
            .ToArray();
    }

    public static IReadOnlyList<AppSection> SectionsFor(WorkspaceApp app, SessionStore session) =>
        app.Sections
            .Select(section => section with
            {
                Links = section.Links
                                    .Where(link => Permitted(link.Permission, session))
                                    .ToArray()
            })
            .Where(section => section.Links.Count > 0)
            .ToArray();

    public static WorkspaceApp? Match(string path)
    {
        var normalized = Normalize(path);

        return All.FirstOrDefault(app => Matches(app.Href, normalized))
            ?? All.FirstOrDefault(app => app.Sections
                .SelectMany(section => section.Links)
                .Any(link => Matches(link.Href, normalized)));
    }

    public static AppLink? LinkFor(WorkspaceApp app, string path, string fragment)
    {
        var normalized = Normalize(path);

        return app.Sections
            .SelectMany(section => section.Links)
            .Where(link => (
                    link.Exact ?
                        (normalized == PathOf(link.Href)) : Matches(link.Href, normalized)
                    ) && FragmentOf(link.Href) == fragment)
            .OrderByDescending(link => PathOf(link.Href).Length)
            .FirstOrDefault();
    }

    public static string PathOf(string href) => Normalize(FragmentSplit(href).Path);

    public static SvgIcon IconFor(string href) => PathOf(href) switch
    {
        "/" => Lucide.House,
        "/flow" => Lucide.Kanban,
        "/flow/order-to-cash" => Lucide.Tag,
        "/flow/procure-to-pay" => Lucide.ShoppingCart,
        "/flow/plan-to-produce" => Lucide.Factory,
        "/items" => Lucide.Package,
        "/categories" => Lucide.Layers,
        "/price-lists" => Lucide.Tag,
        "/supplier-prices" => Lucide.Receipt,
        "/currencies" => Lucide.Banknote,
        "/units" => Lucide.Ruler,
        "/units/conversions" => Lucide.ArrowLeftRight,
        "/partners" => Lucide.Users,
        "/stock" => Lucide.Warehouse,
        "/stock/availability" => Lucide.Gauge,
        "/stock/balances" => Lucide.Scale,
        "/stock/ledger" => Lucide.Book,
        "/stock/postings" => Lucide.ClipboardList,
        "/stock/adjustments" => Lucide.SlidersHorizontal,
        "/stock/cycle-counts" => Lucide.ClipboardCheck,
        "/stock/transfers" => Lucide.ArrowRightLeft,
        "/stock/playground" => Lucide.Move,
        "/stock/moves" => Lucide.Move,
        "/stock/reservations" => Lucide.Lock,
        "/stock/reconciliation" => Lucide.Scale,
        "/stock/settings" => Lucide.Settings,
        "/procurement" => Lucide.ShoppingCart,
        "/procurement/requisitions" => Lucide.Clipboard,
        "/procurement/rfqs" => Lucide.FileText,
        "/procurement/orders" => Lucide.ShoppingCart,
        "/procurement/receipts" => Lucide.Inbox,
        "/procurement/returns" => Lucide.Undo2,
        "/procurement/supplier-performance" => Lucide.TrendingUp,
        "/manufacturing" => Lucide.Factory,
        "/manufacturing/definitions" => Lucide.Layers,
        "/manufacturing/work-centers" => Lucide.Wrench,
        "/manufacturing/orders" => Lucide.Factory,
        "/manufacturing/material-planning" => Lucide.Timeline,
        "/sales" => Lucide.Tag,
        "/sales/quotations" => Lucide.FileText,
        "/sales/compose" => Lucide.WandSparkles,
        "/sales/orders" => Lucide.Tag,
        "/sales/deliveries" => Lucide.Truck,
        "/sales/returns" => Lucide.Undo2,
        "/sales/invoices" => Lucide.Receipt,
        "/quality" => Lucide.CircleCheck,
        "/quality/plans" => Lucide.ClipboardCheck,
        "/quality/inspections" => Lucide.SquareCheck,
        "/quality/certificates" => Lucide.FileText,
        "/quality/playground" => Lucide.Workflow,
        "/quality/equipment" => Lucide.Ruler,
        "/quality/gates" => Lucide.Workflow,
        "/quality/nonconformances" => Lucide.TriangleExclamationPoint,
        "/quality/reason-codes" => Lucide.List,
        "/quality/corrective-actions" => Lucide.Wrench,
        "/accounting" => Lucide.Book,
        "/accounting/accounts" => Lucide.List,
        "/accounting/posting-rules" => Lucide.Settings,
        "/accounting/periods" => Lucide.Calendar,
        "/accounting/journals" => Lucide.Book,
        "/accounting/customer-invoices" => Lucide.FileText,
        "/accounting/tax-invoices" => Lucide.Receipt,
        "/accounting/customer-credit-notes" => Lucide.FileMinus,
        "/accounting/supplier-invoices" => Lucide.Receipt,
        "/accounting/supplier-notes" => Lucide.FileMinus,
        "/accounting/supplier-payments" => Lucide.CreditCard,
        "/accounting/customer-receipts" => Lucide.Banknote,
        "/accounting/payment-instructions" => Lucide.QrCode,
        "/accounting/bank-statements" => Lucide.Building,
        "/accounting/fixed-assets" => Lucide.Landmark,
        "/tax" => Lucide.Percent,
        "/reports" => Lucide.ChartColumn,
        "/structure" => Lucide.Building,
        "/structure/entities" => Lucide.Building,
        "/structure/facilities" => Lucide.Factory,
        "/structure/warehouses" => Lucide.Warehouse,
        "/structure/locations" => Lucide.MapPin,
        "/structure/departments" => Lucide.Users,
        "/platform/approvals" => Lucide.Inbox,
        "/platform/approval-configurations" => Lucide.Shield,
        "/platform/document-series" => Lucide.FileText,
        "/platform/security" => Lucide.KeyRound,
        "/platform/settings" => Lucide.Settings,
        "/access" => Lucide.Users,
        "/audit" => Lucide.Shield,
        "/integrations" => Lucide.Webhook,
        _ => Lucide.Dot
    };

    private static bool Permitted(string? permission, SessionStore session) =>
        permission is null || session.HasPermission(permission);

    private static bool Matches(string href, string normalizedPath)
    {
        var target = PathOf(href);

        return normalizedPath == target || normalizedPath.StartsWith(target + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
    {
        var value = FragmentSplit(path).Path.TrimEnd('/');
        return value.Length == 0 ? "/" : value;
    }

    private static (string Path, string Fragment) FragmentSplit(string href)
    {
        var index = href.IndexOf('#');

        return index < 0
            ? (href, string.Empty)
            : (href[..index], href[(index + 1)..]);
    }

    private static string FragmentOf(string href) => FragmentSplit(href).Fragment;
}
