using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Rfqs;

public partial class RfqCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<PurchaseRequisition> Requisitions { get; set; } = [];

    [Parameter, EditorRequired] public IEnumerable<BusinessPartner> Suppliers { get; set; } = [];

    [Parameter] public EventCallback<Rfq> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _rfqRequisitionId;
    private string _rfqDeadline = DateTimeOffset.UtcNow.AddDays(7).ToString("yyyy-MM-ddTHH:mm");
    private HashSet<Guid> _rfqSupplierIds = [];

    private PurchaseRequisition? RfqRequisition =>
        Requisitions.FirstOrDefault(x => x.Id == _rfqRequisitionId && x.Status == "approved");

    private void ToggleRfqSupplier(Guid supplierId, ChangeEventArgs args)
    {
        if (args.Value is true)
        {
            _rfqSupplierIds.Add(supplierId);
        }
        else
        {
            _rfqSupplierIds.Remove(supplierId);
        }
    }

    private async Task CreateRfqAsync()
    {
        _actionProblem = null;

        if (RfqRequisition is not { } requisition || requisition.Lines.Count == 0)
        {
            _actionProblem = Missing("purchaseRequisitionId", UiText.T("Choose an approved requisition."));
            return;
        }

        if (!DateTimeOffset.TryParse(
                _rfqDeadline,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var deadline)
            || deadline <= DateTimeOffset.UtcNow)
        {
            _actionProblem = Missing("responseDeadline", UiText.T("Enter a future response deadline."));
            return;
        }

        if (_rfqSupplierIds.Count == 0)
        {
            _actionProblem = Missing("invitedSupplierIds", UiText.T("Invite at least one supplier."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<Rfq>("rfqs", new
        {
            legalEntityId = EntityId,
            responseDeadline = deadline,
            invitedSupplierIds = _rfqSupplierIds.ToArray(),
            lines = requisition.Lines.Select(line => new
            {
                purchaseRequisitionLineId = line.Id,
                itemId = line.ItemId,
                quantity = new { value = line.Quantity.Value, uom = line.Quantity.Uom },
            }).ToArray(),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await OnCreated.InvokeAsync(result.Value);
        _rfqRequisitionId = null;
        _rfqSupplierIds = [];
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
