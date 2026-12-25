using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Requisitions;

public partial class RequisitionCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter, EditorRequired] public IEnumerable<Department> Departments { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public EventCallback<PurchaseRequisition> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _requisitionDepartmentId;
    private string _requisitionRequiredDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _peggedDemandRef = "";
    private List<RequisitionLineDraft> _requisitionDraftLines = [new()];

    private void AddRequisitionLine() => _requisitionDraftLines.Add(new RequisitionLineDraft());

    private void RemoveRequisitionLine(RequisitionLineDraft line)
    {
        if (line is null)
        {
            return;
        }

        _requisitionDraftLines.Remove(line);
    }

    private async Task CreateRequisitionAsync()
    {
        _actionProblem = null;

        if (_requisitionDepartmentId is not { } departmentId)
        {
            _actionProblem = Missing("departmentId", UiText.T("Choose a department."));
            return;
        }

        if (!DateOnly.TryParse(_requisitionRequiredDate, CultureInfo.InvariantCulture, out _))
        {
            _actionProblem = Missing("requiredDate", UiText.T("Enter a required date."));
            return;
        }

        var lines = new List<Dictionary<string, object?>>();

        foreach (var draft in _requisitionDraftLines)
        {
            if (draft.ItemId is not { } itemId)
            {
                _actionProblem = Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            if (!TryQuantity(draft.Quantity, out var quantity))
            {
                _actionProblem = Missing("lines.quantity", UiText.T("Enter a quantity greater than zero on every line."));
                return;
            }

            if (!DateOnly.TryParse(draft.NeedDate, CultureInfo.InvariantCulture, out _))
            {
                _actionProblem = Missing("lines.needDate", UiText.T("Enter a need date on every line."));
                return;
            }

            var item = Items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _actionProblem = Missing("lines.itemId", UiText.T("An item is no longer in this list."));
                return;
            }

            object? estimatedPrice = null;

            if (!string.IsNullOrWhiteSpace(draft.EstimatedUnitPrice))
            {
                if (Currency.Length != 3
                    || !decimal.TryParse(draft.EstimatedUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price)
                    || price < 0)
                {
                    _actionProblem = Missing("lines.estimatedUnitPrice", UiText.T("Enter an estimated unit price of zero or more."));
                    return;
                }

                estimatedPrice = new
                {
                    amount = price.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency = Currency
                };
            }

            var line = new Dictionary<string, object?>
            {
                ["itemId"] = itemId,
                ["quantity"] = new { value = quantity, uom = item.BaseUom },
                ["needDate"] = draft.NeedDate
            };

            if (estimatedPrice is not null)
            {
                line["estimatedUnitPrice"] = estimatedPrice;
            }

            lines.Add(line);
        }

        _busy = true;

        var result = await Api.PostAsync<PurchaseRequisition>(
            "purchase-requisitions",
            new
            {
                legalEntityId = EntityId,
                departmentId,
                requiredDate = _requisitionRequiredDate,
                peggedDemandRef = string.IsNullOrWhiteSpace(_peggedDemandRef) ? null : _peggedDemandRef.Trim(),
                lines
            },
            idempotencyKey: NewKey("purchase_requisition"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await OnCreated.InvokeAsync(result.Value);
        _requisitionDraftLines = [new()];
    }

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class RequisitionLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string NeedDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public string EstimatedUnitPrice { get; set; } = "";
    }
}
