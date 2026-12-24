using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData.Panels.Partners;

public partial class PaymentTermsPanel
{
    [Parameter] public IReadOnlyList<PaymentTerms> Terms { get; set; } = [];

    [Parameter] public ApiProblem? TermsProblem { get; set; }

    [Parameter] public bool CanReadTerms { get; set; }

    [Parameter] public bool CanManageTerms { get; set; }

    [Parameter] public EventCallback OnTermsChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    private bool _busy;

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task SetSuccessAsync(string? success) =>
        await SuccessChanged.InvokeAsync(success);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    private string _newTermCode = "";
    private string _newTermName = "";
    private int _newTermNetDays = 30;
    private string _newTermRule = "invoice_date";
    private string _newTermDiscountDays = "";
    private string _newTermDiscountPercent = "";

    private bool _showInactiveTerms;
    private Guid? _editingTermId;
    private string _editTermName = "";
    private int _editTermNetDays = 30;
    private string _editTermRule = "invoice_date";
    private string _editTermDiscountDays = "";
    private string _editTermDiscountPercent = "";

    private IEnumerable<PaymentTerms> VisibleTerms =>
        Terms.Where(x => _showInactiveTerms || x.IsActive);

    private async Task CreatePaymentTermsAsync()
    {
        await ClearParentAlertsAsync();

        if (_newTermNetDays is < 0 or > 365)
        {
            await SetActionProblemAsync(Missing("netDays", UiText.T("Net days must be between 0 and 365.")));
            return;
        }

        int? discountDays = null;
        decimal? discountPercent = null;
        var hasDays = !string.IsNullOrWhiteSpace(_newTermDiscountDays);
        var hasPercent = !string.IsNullOrWhiteSpace(_newTermDiscountPercent);

        if (hasDays != hasPercent)
        {
            await SetActionProblemAsync(Missing("discount", UiText.T("Set both discount days and discount percent, or neither.")));
            return;
        }

        if (hasDays)
        {
            if (!int.TryParse(_newTermDiscountDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
                || days < 0 || days > _newTermNetDays)
            {
                await SetActionProblemAsync(Missing("discountDays", UiText.T("Discount days must be between zero and net days.")));
                return;
            }

            if (!decimal.TryParse(_newTermDiscountPercent, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
                || percent < 0 || percent > 100)
            {
                await SetActionProblemAsync(Missing("discountPercent", UiText.T("Discount percent must be between zero and 100.")));
                return;
            }

            discountDays = days;
            discountPercent = percent;
        }

        _busy = true;

        var result = await Api.PostAsync<PaymentTerms>(
            "payment-terms",
            new
            {
                code = _newTermCode.Trim().ToUpperInvariant(),
                name = _newTermName.Trim(),
                netDays = _newTermNetDays,
                dueDateRule = _newTermRule,
                discountDays,
                discountPercent,
            },
            idempotencyKey: NewKey("payment_terms"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Payment terms {0} created.", result.Value.Code));
        _newTermCode = "";
        _newTermName = "";
        _newTermNetDays = 30;
        _newTermDiscountDays = "";
        _newTermDiscountPercent = "";

        await OnTermsChanged.InvokeAsync();
    }

    private async Task StartEditTermAsync(PaymentTerms term)
    {
        await ClearParentAlertsAsync();
        _editingTermId = term.Id;
        _editTermName = term.Name;
        _editTermNetDays = term.NetDays;
        _editTermRule = term.DueDateRule;
        _editTermDiscountDays = term.DiscountDays?.ToString(CultureInfo.InvariantCulture) ?? "";
        _editTermDiscountPercent = term.DiscountPercent?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
    }

    private async Task CancelEditTermAsync()
    {
        _editingTermId = null;
        await SetActionProblemAsync(null);
    }

    private async Task SaveTermAsync()
    {
        await ClearParentAlertsAsync();

        if (_editingTermId is not { } termId)
        {
            return;
        }

        var existing = Terms.FirstOrDefault(x => x.Id == termId);

        if (existing is null)
        {
            _editingTermId = null;
            return;
        }

        var name = _editTermName.Trim();

        if (name.Length == 0)
        {
            await SetActionProblemAsync(Missing("name", UiText.T("Enter a payment terms name.")));
            return;
        }

        if (_editTermNetDays is < 0 or > 365)
        {
            await SetActionProblemAsync(Missing("netDays", UiText.T("Net days must be between 0 and 365.")));
            return;
        }

        int? discountDays = null;
        decimal? discountPercent = null;
        var hasDays = !string.IsNullOrWhiteSpace(_editTermDiscountDays);
        var hasPercent = !string.IsNullOrWhiteSpace(_editTermDiscountPercent);

        if (hasDays != hasPercent)
        {
            await SetActionProblemAsync(Missing("discount", UiText.T("Set both discount days and discount percent, or neither.")));
            return;
        }

        if (hasDays)
        {
            if (!int.TryParse(_editTermDiscountDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
                || days < 0 || days > _editTermNetDays)
            {
                await SetActionProblemAsync(Missing("discountDays", UiText.T("Discount days must be between zero and net days.")));
                return;
            }

            if (!decimal.TryParse(_editTermDiscountPercent, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
                || percent < 0 || percent > 100)
            {
                await SetActionProblemAsync(Missing("discountPercent", UiText.T("Discount percent must be between zero and 100.")));
                return;
            }

            discountDays = days;
            discountPercent = percent;
        }

        _busy = true;

        object discountDaysValue = discountDays is { } daysValue ? daysValue : ApiNull.Value;
        object discountPercentValue = discountPercent is { } percentValue ? percentValue : ApiNull.Value;
        var result = await Api.PatchAsync<PaymentTerms>(
            $"payment-terms/{existing.Id}",
            new
            {
                name,
                netDays = _editTermNetDays,
                dueDateRule = _editTermRule,
                discountDays = discountDaysValue,
                discountPercent = discountPercentValue,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Payment terms {0} updated.", result.Value.Code));
        _editingTermId = null;
        await OnTermsChanged.InvokeAsync();
    }

    private async Task DeactivateTermAsync(PaymentTerms term)
    {
        await ClearParentAlertsAsync();
        _busy = true;

        var result = await Api.PostAsync<PaymentTerms>(
            $"payment-terms/{term.Id}/deactivate",
            new { },
            ifMatch: term.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Payment terms {0} deactivated.", result.Value.Code));

        if (_editingTermId == term.Id)
        {
            _editingTermId = null;
        }

        await OnTermsChanged.InvokeAsync();
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
