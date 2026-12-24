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

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Platform
{
    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Tenant> _tenants = [];

    private IReadOnlyList<RankedBars.Item> TenantsByCountry =>
        _tenants
            .GroupBy(tenant => tenant.CountryCode)
            .Select(group => new RankedBars.Item(group.Key, group.Count()))
            .OrderByDescending(item => item.Value)
            .ThenBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    private ProvisionedTenant? _result;
    private bool _uploading;
    private IBrowserFile? _attachmentFile;
    private ApiProblem? _attachmentProblem;
    private string? _attachmentSuccess;
    private Attachment? _attachment;

    private string _legalName = "";
    private string _countryCode = "";
    private string _timeZone = "";
    private string _baseCurrency = "";
    private string _requestKey = Guid.NewGuid().ToString("N");

    protected override async Task OnInitializedAsync()
    {
        if (Session.TenantId is not null)
        {
            Nav.NavigateTo("/", replace: true);
            return;
        }

        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;

        var result = await Api.GetAllAsync<Tenant>("tenants");

        if (result.Ok && result.Value is not null)
        {
            _tenants = result.Value;
        }
        else
        {
            _pageProblem = result.Problem;
        }

        _loading = false;
    }

    private async Task ProvisionAsync()
    {
        _busy = true;
        _actionProblem = null;
        _success = null;
        _result = null;

        var result = await Api.PostAsync<ProvisionedTenant>(
            "tenants",
            new
            {
                legalName = _legalName.Trim(),
                countryCode = _countryCode.Trim(),
                timeZone = _timeZone.Trim(),
                baseCurrency = _baseCurrency.Trim(),
            },
            idempotencyKey: _requestKey.Trim());

        if (result.Ok && result.Value is not null)
        {
            _result = result.Value;
            _success = result.Status == 200
                ? UiText.T("Tenant {0} was already provisioned; its identifiers are replayed.", result.Value.TenantId)
                : UiText.T("Tenant {0} is provisioned.", result.Value.TenantId);
            await LoadAsync();
        }
        else
        {
            _actionProblem = result.Problem;
        }

        _busy = false;
    }

    private void SelectAttachment(InputFileChangeEventArgs args)
    {
        _attachmentFile = args.File;
        _attachmentProblem = null;
        _attachmentSuccess = null;
        _attachment = null;
    }

    private async Task UploadAttachmentAsync()
    {
        if (_result is null || _attachmentFile is null)
        {
            return;
        }

        _uploading = true;
        _attachmentProblem = null;
        _attachmentSuccess = null;
        _attachment = null;

        try
        {
            const long limit = 26_214_400;

            if (_attachmentFile.Size > limit)
            {
                _attachmentProblem = new ApiProblem(
                    "WEB_FILE_TOO_LARGE",
                    UiText.T("The signed order may not exceed 25 MB."),
                    0,
                    new Dictionary<string, string> { ["file"] = UiText.T("At most 25 MB.") });
                return;
            }

            await using var source = _attachmentFile.OpenReadStream(limit);
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer);

            var result = await Api.PostFileAsync<Attachment>(
                "attachments",
                _attachmentFile.Name,
                ContentTypeFor(_attachmentFile),
                buffer.ToArray(),
                new Dictionary<string, string>
                {
                    ["tenantId"] = _result.TenantId.ToString(),
                    ["entityType"] = "tenant",
                    ["entityId"] = _result.TenantId.ToString(),
                });

            if (result.Ok && result.Value is not null)
            {
                _attachment = result.Value;
                _attachmentSuccess = UiText.T("Attachment {0} stored.", result.Value.Id);
            }
            else
            {
                _attachmentProblem = result.Problem;
            }
        }
        catch (IOException)
        {
            _attachmentProblem = new ApiProblem(
                "WEB_FILE_TOO_LARGE",
                UiText.T("The file could not be read within the 25 MB limit."),
                0,
                new Dictionary<string, string>());
        }
        finally
        {
            _uploading = false;
        }
    }

    private static string ContentTypeFor(IBrowserFile file)
    {
        if (!string.IsNullOrWhiteSpace(file.ContentType))
        {
            return file.ContentType;
        }

        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream",
        };
    }
}
