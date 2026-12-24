using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ProblemAlert
{
    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ElementReference _root;
    private ApiProblem? _lastFocused;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Problem is null || ReferenceEquals(Problem, _lastFocused))
        {
            _lastFocused = Problem;
            return;
        }

        _lastFocused = Problem;
        await JS.InvokeVoidAsync("mwShell.focusFirstInvalid", _root);
    }

    [Parameter] public ApiProblem? Problem { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    private string SignInHref => $"/sign-in?returnUrl={Uri.EscapeDataString(new Uri(Nav.Uri).PathAndQuery)}";

    private bool ShowRetry => Problem is { Code: not "WEB_VALIDATION_FAILED" } problem && problem.Status is 0 or >= 500;

    private async Task Retry()
    {
        if (OnRetry.HasDelegate)
        {
            await OnRetry.InvokeAsync();
            return;
        }

        Nav.NavigateTo(Nav.Uri, forceLoad: true);
    }

    private static SvgIcon IconFor(ApiProblem problem) => problem.Status switch
    {
        401 => Lucide.Clock,
        403 => Lucide.Shield,
        404 => Lucide.Search,
        _ => Lucide.TriangleExclamationPoint
    };

    private static string? HumanDetail(ApiProblem problem)
    {
        if (problem.Code == "WEB_VALIDATION_FAILED")
        {
            return null;
        }

        var detail = problem.Detail;
        return string.IsNullOrWhiteSpace(detail) || LooksTechnical(detail) ? null : detail;
    }

    private static bool HasTechnicalDetail(ApiProblem problem) =>
        !problem.Code.StartsWith("WEB_", StringComparison.Ordinal)
        && (problem.Status > 0 || !string.IsNullOrWhiteSpace(problem.Code));

    private static bool LooksTechnical(string text) =>
        text.Equals(text.ToUpperInvariant()) && !text.Any(char.IsWhiteSpace);

    private static IReadOnlyList<string> FieldMessages(ApiProblem problem) =>
        problem.Fields
            .Where(field => !string.IsNullOrWhiteSpace(field.Value) && field.Value.Any(char.IsWhiteSpace))
            .Select(field => $"{field.Key}: {field.Value}")
            .Distinct()
            .ToArray();
}
