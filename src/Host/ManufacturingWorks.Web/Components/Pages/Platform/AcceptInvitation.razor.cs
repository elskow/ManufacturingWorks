using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class AcceptInvitation
{

    [SupplyParameterFromQuery] public Guid? InvitationId { get; set; }

    [SupplyParameterFromQuery] public string? Token { get; set; }

    [SupplyParameterFromQuery] public string? Error { get; set; }

    [SupplyParameterFromQuery] public string? Detail { get; set; }

    private ApiProblem? _problem;

    protected override void OnInitialized()
    {
        if (!string.IsNullOrWhiteSpace(Error))
        {
            _problem = new ApiProblem(
                Error,
                string.IsNullOrWhiteSpace(Detail) ? UiText.T("The invitation could not be accepted.") : Detail,
                0,
                new Dictionary<string, string>());
        }
    }
}
