using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class FlowChainDialog
{
    [Parameter, EditorRequired] public ChainPlan Plan { get; set; } = default!;

    [Parameter] public IReadOnlyList<ChainStepResult>? Progress { get; set; }

    [Parameter] public ApiProblem? Problem { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnConfirm { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public string? ProblemHref { get; set; }

    [Parameter] public string ProblemHrefLabel { get; set; } = UiText.T("Open the page that resolves this");

    private ChainStepResult? ResultOf(ChainStep step) =>
        Progress?.FirstOrDefault(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal));

    private ChainStepState StateOf(ChainStep step) => ResultOf(step)?.State ?? ChainStepState.Pending;

    private static string StepClass(ChainStepState state) =>
        state == ChainStepState.Failed
            ? "grid grid-cols-[auto_minmax(0,1fr)_auto] items-start gap-2.5 rounded-control border border-danger-line bg-danger-bg px-2.5 py-2"
            : "grid grid-cols-[auto_minmax(0,1fr)_auto] items-start gap-2.5 rounded-control border border-line bg-surface-2 px-2.5 py-2";

    private static string DotClass(ChainStepState state) => state switch
    {
        ChainStepState.Running => "mt-px grid size-[1.125rem] place-items-center rounded-full border-2 border-line-strong bg-surface border-t-accent animate-[spin_700ms_linear_infinite] motion-reduce:animate-none",
        ChainStepState.Done => "mt-px grid size-[1.125rem] place-items-center rounded-full border-2 border-success-line bg-success-bg text-success",
        ChainStepState.Skipped => "mt-px grid size-[1.125rem] place-items-center rounded-full border-2 border-dashed border-muted bg-transparent",
        ChainStepState.Failed => "mt-px grid size-[1.125rem] place-items-center rounded-full border-2 border-danger-line bg-surface text-danger-text",
        _ => "mt-px grid size-[1.125rem] place-items-center rounded-full border-2 border-line-strong bg-line-strong"
    };

    private static string LabelClass(ChainStepState state) =>
        state == ChainStepState.Skipped
            ? "m-0 text-[0.8125rem] font-medium text-muted"
            : "m-0 text-[0.8125rem] font-semibold text-ink";

    private static string StateClass(ChainStepState state) => state switch
    {
        ChainStepState.Done => "whitespace-nowrap text-[0.6875rem] font-semibold uppercase tracking-[0.06em] text-success",
        ChainStepState.Failed => "whitespace-nowrap text-[0.6875rem] font-semibold uppercase tracking-[0.06em] text-danger-text",
        _ => "whitespace-nowrap text-[0.6875rem] font-semibold uppercase tracking-[0.06em] text-muted"
    };

    private static string LabelOf(ChainStepState state) => state switch
    {
        ChainStepState.Running => UiText.T("Running"),
        ChainStepState.Done => UiText.T("Done"),
        ChainStepState.Skipped => UiText.T("Skipped"),
        ChainStepState.Failed => UiText.T("Failed"),
        _ => UiText.T("Waiting")
    };
}
