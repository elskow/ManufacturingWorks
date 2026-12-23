using Microsoft.AspNetCore.Components;
using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Nonconformances;

public partial class NonconformanceDetail
{
    [Parameter] public Nonconformance Nonconformance { get; set; } = null!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<LotView> Lots { get; set; } = [];

    [Parameter] public IReadOnlyList<Inspection> Inspections { get; set; } = [];

    [Parameter] public IReadOnlyList<Nonconformance> Nonconformances { get; set; } = [];

    [Parameter] public IReadOnlyList<Membership> Members { get; set; } = [];

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<Nonconformance> OnDispose { get; set; }

    [Parameter] public EventCallback<Nonconformance> OnEdit { get; set; }

    [Parameter] public EventCallback<Nonconformance> OnCorrect { get; set; }

    [Parameter] public EventCallback<Nonconformance> OnVoid { get; set; }

    [Inject] private SessionStore Session { get; set; } = default!;

    private string OwnerLabel =>
        Nonconformance.OwnerId is not { } ownerId
            ? "Unassigned"
            : Members.FirstOrDefault(x => x.UserId == ownerId)?.Email
                ?? (ownerId == Session.UserId ? Session.Email : null)
                ?? QualitySupport.ShortId(ownerId);

    private string SupplierLabel
    {
        get
        {
            var code = Nonconformance.SupplierCode?.Trim() ?? "";
            var name = Nonconformance.SupplierName?.Trim() ?? "";

            if (code.Length > 0 || name.Length > 0)
            {
                return code.Length == 0 ? name : name.Length == 0 ? code : $"{code} · {name}";
            }

            return Nonconformance.SupplierId is null ? "—" : QualitySupport.ShortId(Nonconformance.SupplierId);
        }
    }

    private string PurchaseOrderLabel =>
        !string.IsNullOrWhiteSpace(Nonconformance.PurchaseOrderNumber)
            ? Nonconformance.PurchaseOrderNumber
            : QualitySupport.ShortId(Nonconformance.PurchaseOrderId);

    private static readonly string[] NonconformanceProgressSteps = ["Open", "Closed"];

    private bool _canRecord => Session.HasPermission("quality.nonconformance.record");

    private bool _canDecide => Session.HasPermission("quality.disposition.decide");

    private string SuccessorLabel(Guid successorId) =>
        Nonconformances.FirstOrDefault(x => x.Id == successorId)?.NonconformanceNumber
        ?? QualitySupport.ShortId(successorId);

    private static int NonconformanceProgressIndex(string status) =>
        status switch
        {
            "open" => 0,
            "closed" => 1,
            _ => -1
        };

    private IReadOnlyList<DocumentFlow.Step> NonconformanceFlow(Nonconformance nonconformance)
    {
        var steps = new List<DocumentFlow.Step>();

        if (nonconformance.InspectionId is { } inspectionId)
        {
            var inspection = Inspections.FirstOrDefault(x => x.Id == inspectionId);
            steps.Add(inspection is null
                ? new("Inspection", QualitySupport.ShortId(inspectionId), Lucide.SquareCheck, Muted: true)
                : new("Inspection", inspection.InspectionNumber, Lucide.SquareCheck, inspection.Status,
                    $"/quality/inspections?entity={nonconformance.LegalEntityId}&inspection={inspectionId}"));
        }
        else
        {
            steps.Add(new("Inspection", "Not linked", Lucide.SquareCheck, Muted: true));
        }

        steps.Add(new("Nonconformance", nonconformance.NonconformanceNumber, Lucide.TriangleExclamationPoint, nonconformance.Status, Current: true));

        if (nonconformance.IsVoided)
        {
            steps.Add(new("Void", nonconformance.VoidReason ?? "Voided", Lucide.Undo2,
                nonconformance.Status));
        }
        else if (!string.IsNullOrWhiteSpace(nonconformance.CorrectionReasonCode))
        {
            steps.Add(new("Correction", nonconformance.CorrectionReasonCode, Lucide.Undo2,
                nonconformance.SuccessorNonconformanceId is null ? null : QualitySupport.ShortId(nonconformance.SuccessorNonconformanceId)));
        }
        else
        {
            var disposed = nonconformance.RemainingQuantity.Amount <= 0;
            steps.Add(new("Disposition", disposed ? "Applied" : "Pending", Lucide.SlidersHorizontal, Muted: !disposed));
        }

        if (!nonconformance.IsVoided)
        {
            var posted = nonconformance.Dispositions.Count > 0;
            steps.Add(new("Stock", posted ? "Posted" : "Pending", Lucide.Book,
                Href: posted ? $"/stock/ledger?entity={nonconformance.LegalEntityId}" : null, Muted: !posted));
        }

        return steps;
    }
}
