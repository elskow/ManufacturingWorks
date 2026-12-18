using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement;

public partial class Procurement
{
    [Parameter] public string? Section { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "order")]
    public Guid? ReceiptOrderPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "requisition")]
    public Guid? RequisitionPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "receipt")]
    public Guid? ReceiptDetailPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "quotation")]
    public Guid? QuotationPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "invoice")]
    public Guid? InvoicePreselect { get; set; }

    [Inject] private NavigationManager Nav { get; set; } = default!;

    private static readonly string[] KnownSections =
    [
        "requisitions", "rfqs", "orders", "receipts",
        "returns", "matching", "settings", "supplier-performance",
    ];

    private Guid? _entityId;
    private bool _entityInitialized;

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private void EntityChanged(Guid? entityId)
    {
        _entityId = entityId;

        if (!_entityInitialized)
        {
            _entityInitialized = true;
            return;
        }

        if (entityId is { } id)
        {
            Nav.NavigateTo($"/procurement/{CurrentSection}?entity={id}", replace: true);
        }
    }
}
