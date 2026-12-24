using System.Globalization;
using Microsoft.AspNetCore.Components;
using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Inspections;

public partial class InspectionDetail
{
    [Parameter] public Inspection Inspection { get; set; } = null!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<LotView> Lots { get; set; } = [];

    [Parameter] public IReadOnlyList<InspectionPlan> Plans { get; set; } = [];

    [Parameter] public IReadOnlyList<CertificateOfAnalysis> Certificates { get; set; } = [];

    [Parameter] public IReadOnlyList<Nonconformance> Nonconformances { get; set; } = [];

    [Parameter] public IReadOnlyList<Inspection> Inspections { get; set; } = [];

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<Inspection> OnRecordResult { get; set; }

    [Parameter] public EventCallback<InspectionReleaseRequest> OnRelease { get; set; }

    [Parameter] public EventCallback<Inspection> OnReverseRelease { get; set; }

    [Parameter] public EventCallback<Inspection> OnReinspect { get; set; }

    [Parameter] public EventCallback<Inspection> OnAmended { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private IReadOnlyList<string> InspectionProgressSteps =>
        [UiText.T("Pending"), UiText.T("In Progress"), UiText.T("Completed")];

    private bool _canRecord => Session.HasPermission("quality.inspection.record");

    private bool _canDecide => Session.HasPermission("quality.disposition.decide");

    private bool _canAmend => _canRecord
        && Inspection.Status is "passed" or "failed"
        && Inspection.ReleasedQuantity.Amount == 0;

    private InspectionResult? _amendResult;
    private string _amendReason = "";
    private string _amendMeasuredValue = "";
    private string _amendObservation = "";
    private string _amendInspectedAt = "";
    private bool _amendBusy;
    private ApiProblem? _amendProblem;

    private IReadOnlyList<Inspection> Reinspections =>
        Inspections.Where(x => x.ReinspectionOfInspectionId == Inspection.Id)
            .OrderByDescending(x => x.InspectionNumber, StringComparer.Ordinal)
            .ToList();

    private string OriginalInspectionLabel =>
        Inspection.ReinspectionOfInspectionId is { } originalId
            ? Inspections.FirstOrDefault(x => x.Id == originalId)?.InspectionNumber
                ?? QualitySupport.ShortId(originalId)
            : "";

    private void BeginAmend(InspectionResult result)
    {
        _amendResult = result;
        _amendReason = "";
        _amendMeasuredValue = result.MeasuredValue ?? "";
        _amendObservation = result.Observation ?? "";
        _amendInspectedAt = "";
        _amendProblem = null;
    }

    private void CancelAmend()
    {
        if (_amendBusy)
        {
            return;
        }

        _amendResult = null;
        _amendProblem = null;
    }

    private async Task SubmitAmendAsync()
    {
        if (_amendResult is not { } result || _amendBusy)
        {
            return;
        }

        _amendProblem = null;

        if (string.IsNullOrWhiteSpace(_amendReason))
        {
            _amendProblem = QualitySupport.Missing("reason", UiText.T("Explain why the result is being amended."));
            return;
        }

        DateTimeOffset? inspectedAt = null;

        if (!string.IsNullOrWhiteSpace(_amendInspectedAt))
        {
            if (!DateTimeOffset.TryParse(
                _amendInspectedAt.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsedInspectedAt))
            {
                _amendProblem = QualitySupport.Missing("inspectedAt", UiText.T("Enter a valid inspection timestamp or leave it blank."));
                return;
            }

            inspectedAt = parsedInspectedAt;
        }

        _amendBusy = true;

        var response = await Api.PostAsync<Inspection>(
            $"inspections/{Inspection.Id}/results/{result.Id}/amend",
            new
            {
                reason = _amendReason.Trim(),
                measuredValue = _amendMeasuredValue.Trim(),
                observation = _amendObservation.Trim(),
                inspectedAt,
            },
            ifMatch: Inspection.Version);

        _amendBusy = false;

        if (!response.Ok || response.Value is null)
        {
            _amendProblem = response.Problem;
            return;
        }

        _amendResult = null;
        await OnAmended.InvokeAsync(response.Value);
    }

    private Task ReinspectAsync() => OnReinspect.InvokeAsync(Inspection);

    private static string AmendmentValue(string? measuredValue, string? observation) =>
        !string.IsNullOrWhiteSpace(measuredValue)
            ? measuredValue
            : QualitySupport.Text(observation);

    private static string AmendmentOutcome(bool passed) => passed ? UiText.T("Pass") : UiText.T("Fail");

    private IReadOnlyList<CertificateOfAnalysis> InspectionCertificates =>
        Certificates
            .Where(x => x.InspectionId == Inspection.Id)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Number, StringComparer.Ordinal)
            .ToList();

    private string? _releaseQuantity;
    private string? _releaseError;

    private string ReverseReleasePrompt =>
        UiText.T(
            "Return the latest active release of {0} from {1} to quality hold? Earlier releases and any unreleased remainder stay intact.",
            QualitySupport.ItemLabel(Items, Inspection.ItemId),
            Inspection.InspectionNumber);

    private string ReleaseStateLabel =>
        Inspection.ReleasedAt is { } releasedAt
            ? UiText.T("Available since {0}", QualitySupport.Timestamp(releasedAt, Timezone))
            : Inspection.ReleasedQuantity.Amount > 0
                ? UiText.T("Partially released · {0}", Display.Quantity(Inspection.ReleasedQuantity))
                : Inspection.ReleaseReversedAt is { } reversedAt
                    ? UiText.T("Release reversed {0}", QualitySupport.Timestamp(reversedAt, Timezone))
                    : Inspection.Status == "passed"
                        ? UiText.T("Held at quality")
                        : UiText.T("Not released");

    private async Task ReleaseAsync()
    {
        _releaseError = null;

        if (!string.IsNullOrWhiteSpace(_releaseQuantity) && !QualitySupport.TryPositive(_releaseQuantity, out _))
        {
            _releaseError = UiText.T("Enter a quantity greater than zero or leave the field blank to release the remainder.");
            return;
        }

        await OnRelease.InvokeAsync(new InspectionReleaseRequest(
            Inspection,
            string.IsNullOrWhiteSpace(_releaseQuantity) ? null : _releaseQuantity.Trim()));
    }

    private string RevisionLabel
    {
        get
        {
            var plan = Plans.FirstOrDefault(x => x.Id == Inspection.InspectionPlanId);
            var revision = plan?.Revisions.FirstOrDefault(x => x.Id == Inspection.PlanRevisionId);

            if (plan is not null && revision is not null)
            {
                return UiText.T("{0} · Revision {1}", plan.PlanNumber, revision.RevisionNumber);
            }

            return plan?.PlanNumber ?? QualitySupport.ShortId(Inspection.PlanRevisionId);
        }
    }

    private IReadOnlyList<InspectionCharacteristic> PinnedCharacteristics
    {
        get
        {
            var plan = Plans.FirstOrDefault(x => x.Id == Inspection.InspectionPlanId)
                ?? Plans.FirstOrDefault(x => x.Revisions.Any(revision => revision.Id == Inspection.PlanRevisionId));
            return plan?.Revisions.FirstOrDefault(revision => revision.Id == Inspection.PlanRevisionId)?.Characteristics ?? [];
        }
    }

    private InspectionResult? ResultFor(string characteristicCode, int sampleNumber) =>
        Inspection.Results.FirstOrDefault(x =>
            x.SampleNumber == sampleNumber
            && string.Equals(x.CharacteristicCode, characteristicCode, StringComparison.OrdinalIgnoreCase));

    private static string CharacteristicLimits(InspectionCharacteristic characteristic)
    {
        if (characteristic.CharacteristicType is "attribute" or "visual")
        {
            return string.IsNullOrWhiteSpace(characteristic.Uom)
                ? UiText.T("Observation")
                : UiText.T("Observation · {0}", characteristic.Uom);
        }

        return UiText.T("{0} to {1} {2}", characteristic.LowerLimit ?? "—", characteristic.UpperLimit ?? "—", characteristic.Uom);
    }

    private static string SampleState(InspectionSample sample) =>
        sample.Results.Any(x => !x.Passed)
            ? UiText.T("Failed")
            : sample.Completed && sample.Passed
                ? UiText.T("Passed")
                : sample.Results.Count > 0
                    ? UiText.T("In progress")
                    : UiText.T("Pending");

    private static string SampleStateClass(InspectionSample sample) =>
        sample.Results.Any(x => !x.Passed)
            ? "border-danger-line bg-danger-bg text-danger-text"
            : sample.Completed && sample.Passed
                ? "border-success-line bg-success-bg text-success"
                : "border-line-strong bg-surface-2 text-muted";

    private static int InspectionProgressIndex(string status) =>
        status switch
        {
            "pending" => 0,
            "in_progress" => 1,
            "passed" or "failed" => 2,
            _ => -1
        };

    private IReadOnlyList<DocumentFlow.Step> InspectionFlow(Inspection inspection)
    {
        var steps = new List<DocumentFlow.Step>();
        var plan = Plans.FirstOrDefault(x => x.Id == inspection.InspectionPlanId)
            ?? Plans.FirstOrDefault(x => x.Revisions.Any(revision => revision.Id == inspection.PlanRevisionId));

        steps.Add(new(UiText.T("Inspection plan"), plan?.PlanNumber ?? QualitySupport.ShortId(inspection.InspectionPlanId), Lucide.ClipboardCheck, plan?.Status,
            $"/quality/plans?entity={inspection.LegalEntityId}"));
        steps.Add(new(UiText.T("Inspection"), inspection.InspectionNumber, Lucide.SquareCheck, inspection.Status, Current: true));

        if (inspection.ReleasedAt is not null)
        {
            steps.Add(new(UiText.T("Stock release"), UiText.T("Available"), Lucide.Package, "released"));
        }
        else if (inspection.ReleasedQuantity.Amount > 0)
        {
            steps.Add(new(UiText.T("Stock release"), UiText.T("Partially released"), Lucide.Package, "partial"));
        }
        else if (inspection.ReleaseReversedAt is not null)
        {
            steps.Add(new(UiText.T("Stock release"), UiText.T("Reversed to quality hold"), Lucide.Undo2, "reversed"));
        }

        var nonconformance = Nonconformances.FirstOrDefault(x => x.InspectionId == inspection.Id);
        steps.Add(nonconformance is null
            ? new(UiText.T("Nonconformance"), UiText.T("Not linked"), Lucide.TriangleExclamationPoint, Muted: true)
            : new(UiText.T("Nonconformance"), nonconformance.NonconformanceNumber, Lucide.TriangleExclamationPoint, nonconformance.Status,
                $"/quality/nonconformances?entity={inspection.LegalEntityId}&nonconformance={nonconformance.Id}"));

        return steps;
    }
}
