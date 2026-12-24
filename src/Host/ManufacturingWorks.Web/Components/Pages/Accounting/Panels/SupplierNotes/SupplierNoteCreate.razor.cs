using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Pages.Accounting.Panels;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.SupplierNotes;

public partial class SupplierNoteCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<SupplierInvoice> SupplierInvoices { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> TaxCodes { get; set; } = [];

    [Parameter] public EventCallback<SupplierNote> OnCreated { get; set; }

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private Guid? _supplierId;
    private Guid? _invoiceId;
    private string _kind = "credit";
    private string _noteDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _reason = "";
    private List<SupplierNoteLineDraft> _lines = [new()];
    private string _idempotencyKey = AccountingInputs.NewKey("supplier-note");
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<BusinessPartner> Suppliers =>
        Partners
            .Where(x => x.IsActive && x.IsSupplier)
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Item> ActiveItems =>
        Items
            .Where(x => x.IsActive)
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IReadOnlyList<TaxCode> InputTaxCodes =>
        TaxCodes
            .Where(x => x.Active && x.Kind == "input")
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

    private IEnumerable<SupplierInvoice> CorrectableInvoices =>
        SupplierInvoices
            .Where(x => (_kind == "debit"
                    ? x.Status is "posted" or "partially_paid" or "paid"
                    : x.Status is "posted" or "partially_paid")
                && x.Currency == Currency
                && (_supplierId is null || x.SupplierId == _supplierId))
            .OrderBy(x => x.InvoiceDate)
            .ThenBy(x => x.DocumentNumber, StringComparer.Ordinal);

    protected override void OnParametersSet()
    {
        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
            _supplierId = null;
            _invoiceId = null;
            _reason = "";
            _lines = [new SupplierNoteLineDraft()];
            _idempotencyKey = AccountingInputs.NewKey("supplier-note");
        }
    }

    private void SupplierChanged() => _invoiceId = null;

    private void KindChanged() => _invoiceId = null;

    private void AddLine() => _lines.Add(new SupplierNoteLineDraft());

    private void RemoveLine(SupplierNoteLineDraft line)
    {
        if (_lines.Count > 1)
        {
            _lines.Remove(line);
        }
    }

    private void LineItemChanged(SupplierNoteLineDraft line)
    {
        if (line.ItemId is { } itemId && Items.FirstOrDefault(x => x.Id == itemId) is { } item)
        {
            line.Uom = item.BaseUom;
        }
    }

    private async Task CreateAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            _problem = AccountingInputs.Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (Currency.Length != 3)
        {
            _problem = AccountingInputs.Missing("currency", UiText.T("The legal entity has no three-letter base currency."));
            return;
        }

        if (_supplierId is not { } supplierId)
        {
            _problem = AccountingInputs.Missing("supplierId", UiText.T("Choose a supplier."));
            return;
        }

        if (_invoiceId is not { } invoiceId)
        {
            _problem = AccountingInputs.Missing("correctsInvoiceId", UiText.T("Choose the posted invoice this note corrects."));
            return;
        }

        if (_kind is not "credit" and not "debit")
        {
            _problem = AccountingInputs.Missing("kind", UiText.T("Choose credit or debit."));
            return;
        }

        if (!DateOnly.TryParseExact(_noteDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var noteDate))
        {
            _problem = AccountingInputs.Missing("noteDate", UiText.T("Choose a note date."));
            return;
        }

        var reason = _reason.Trim();

        if (reason.Length == 0 || reason.Length > 512)
        {
            _problem = AccountingInputs.Missing("reason", UiText.T("Enter a reason of at most 512 characters."));
            return;
        }

        if (_lines.Count == 0)
        {
            _problem = AccountingInputs.Missing("lines", UiText.T("Add at least one line."));
            return;
        }

        var prepared = new List<object>(_lines.Count);

        for (var index = 0; index < _lines.Count; index++)
        {
            var line = _lines[index];
            var description = line.Description.Trim();

            if (description.Length == 0 || description.Length > 256)
            {
                _problem = AccountingInputs.Missing($"lines[{index}].description", UiText.T("Enter a line description of at most 256 characters."));
                return;
            }

            if (!decimal.TryParse(line.Quantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0m)
            {
                _problem = AccountingInputs.Missing($"lines[{index}].quantity", UiText.T("Enter a quantity greater than zero."));
                return;
            }

            if (!AccountingInputs.TryPositiveMoney(line.UnitPrice, Currency, out var unitPrice))
            {
                _problem = AccountingInputs.Missing($"lines[{index}].unitPrice", UiText.T("Enter a unit price greater than zero."));
                return;
            }

            var taxCode = line.TaxCode.Trim().ToUpperInvariant();

            if (taxCode.Length == 0)
            {
                _problem = AccountingInputs.Missing($"lines[{index}].taxCode", UiText.T("Choose an input tax code."));
                return;
            }

            prepared.Add(new
            {
                itemId = line.ItemId,
                description,
                quantity,
                uom = AccountingInputs.NullIfEmpty(line.Uom),
                unitPrice = new
                {
                    amount = unitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency = Currency,
                },
                taxCode,
                accountRole = line.AccountRole,
            });
        }

        _busy = true;

        var result = await Api.PostAsync<SupplierNote>(
            "supplier-notes",
            new
            {
                supplierId,
                legalEntityId = entityId,
                correctsInvoiceId = invoiceId,
                kind = _kind,
                noteDate = noteDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                currency = Currency,
                reason,
                lines = prepared,
            },
            idempotencyKey: _idempotencyKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _supplierId = null;
        _invoiceId = null;
        _kind = "credit";
        _noteDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _reason = "";
        _lines = [new SupplierNoteLineDraft()];
        _idempotencyKey = AccountingInputs.NewKey("supplier-note");
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-supplier-note");
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class SupplierNoteLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Description { get; set; } = "";

        public string Quantity { get; set; } = "1";

        public string Uom { get; set; } = "";

        public string UnitPrice { get; set; } = "";

        public string TaxCode { get; set; } = "";

        public string AccountRole { get; set; } = "expense";
    }
}
