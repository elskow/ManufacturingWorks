using System.Text;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Services;

public static class DocumentPrinter
{
    public static async Task<ApiProblem?> PrintAsync(
        ApiClient api,
        IJSRuntime js,
        string path,
        CancellationToken cancellationToken = default)
    {
        var result = await api.GetBytesAsync(path, cancellationToken);

        if (!result.Ok || result.Value is null)
        {
            return result.Problem ?? new ApiProblem(
                "WEB_DOCUMENT_FAILED",
                "The document could not be loaded.",
                result.Status,
                new Dictionary<string, string>());
        }

        var html = Encoding.UTF8.GetString(result.Value);
        var opened = await js.InvokeAsync<bool>("mwShell.printHtml", html);

        return opened
            ? null
            : new ApiProblem(
                "WEB_PRINT_BLOCKED",
                "The browser blocked the print window. Allow pop-ups and try again.",
                0,
                new Dictionary<string, string>());
    }
}
