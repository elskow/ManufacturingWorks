using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Integrations;

public partial class AttachmentsPanel
{
    private string _attEntityType = "legal_entity";
    private string _attEntityIdText = "";
    private IBrowserFile? _attFile;
    private List<Attachment> _attItems = [];
    private bool _attBusy;
    private ApiProblem? _attProblem;

    private void SelectAttachmentFile(InputFileChangeEventArgs args)
    {
        _attFile = args.FileCount > 0 ? args.File : null;
        _attProblem = null;
    }

    private async Task LoadAttachmentsAsync()
    {
        _attProblem = null;

        if (!Guid.TryParse(_attEntityIdText.Trim(), out var entityId))
        {
            _attProblem = new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Enter the entity identifier."), 400, new Dictionary<string, string> { ["entityId"] = UiText.T("A GUID is required.") });
            return;
        }

        _attBusy = true;

        var result = await Api.GetAllAsync<Attachment>(
            $"attachments?entityType={Uri.EscapeDataString(_attEntityType)}&entityId={entityId}");

        _attBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _attProblem = result.Problem;
            _attItems = [];
            return;
        }

        _attItems = result.Value;
    }

    private async Task UploadAttachmentPanelAsync()
    {
        _attProblem = null;

        if (_attFile is null)
        {
            return;
        }

        if (!Guid.TryParse(_attEntityIdText.Trim(), out var entityId))
        {
            _attProblem = new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Enter the entity identifier."), 400, new Dictionary<string, string> { ["entityId"] = UiText.T("A GUID is required.") });
            return;
        }

        _attBusy = true;

        try
        {
            const long limit = 26_214_400;

            if (_attFile.Size > limit)
            {
                _attProblem = new ApiProblem(
                    "WEB_FILE_TOO_LARGE",
                    UiText.T("The file may not exceed 25 MB."),
                    0,
                    new Dictionary<string, string> { ["file"] = UiText.T("At most 25 MB.") });
                return;
            }

            await using var source = _attFile.OpenReadStream(limit);
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer);

            var fields = new Dictionary<string, string>
            {
                ["entityType"] = _attEntityType,
                ["entityId"] = entityId.ToString(),
            };

            if (Session.TenantId is { } tenantId)
            {
                fields["tenantId"] = tenantId.ToString();
            }

            var result = await Api.PostFileAsync<Attachment>(
                "attachments",
                _attFile.Name,
                ContentTypeFor(_attFile),
                buffer.ToArray(),
                fields);

            if (!result.Ok || result.Value is null)
            {
                _attProblem = result.Problem;
                return;
            }

            _attFile = null;
            await LoadAttachmentsAsync();
        }
        catch (IOException)
        {
            _attProblem = new ApiProblem(
                "WEB_FILE_TOO_LARGE",
                UiText.T("The file could not be read within the 25 MB limit."),
                0,
                new Dictionary<string, string>());
        }
        finally
        {
            _attBusy = false;
        }
    }

    private async Task DownloadAttachmentAsync(Attachment attachment)
    {
        _attProblem = null;
        _attBusy = true;

        var result = await Api.GetBytesAsync($"attachments/{attachment.Id}/content");

        _attBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _attProblem = result.Problem;
            return;
        }

        await JS.InvokeVoidAsync(
            "mwShell.downloadBase64",
            attachment.FileName,
            Convert.ToBase64String(result.Value),
            attachment.ContentType);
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
