using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality;

public partial class QualityOverview
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = null!;

    private Guid? _loadedEntityId;
    private bool _loading = true;
    private ApiProblem? _problem;
    private int _inspectionPlans;
    private int _pendingInspections;
    private int _failedInspections;
    private int _openNonconformances;
    private int _openCorrectiveActions;
    private int _overdueCorrectiveActions;

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        _loading = true;
        _problem = null;

        var plans = await Api.GetAllAsync<InspectionPlan>($"inspection-plans?legalEntityId={EntityId}");
        var inspections = await Api.GetAllAsync<Inspection>($"inspections?legalEntityId={EntityId}");
        var nonconformances = await Api.GetAllAsync<Nonconformance>($"nonconformances?legalEntityId={EntityId}");
        var correctiveActions = await Api.GetAllAsync<CorrectiveAction>($"corrective-actions?legalEntityId={EntityId}");

        if (plans.Ok && plans.Value is not null
            && inspections.Ok && inspections.Value is not null
            && nonconformances.Ok && nonconformances.Value is not null
            && correctiveActions.Ok && correctiveActions.Value is not null)
        {
            _inspectionPlans = plans.Value.Count(row => row.Status == "active");
            _pendingInspections = inspections.Value.Count(row => row.Status is "pending" or "in_progress");
            _failedInspections = inspections.Value.Count(row => row.Status == "failed");
            _openNonconformances = nonconformances.Value.Count(row => row.Status == "open");
            _openCorrectiveActions = correctiveActions.Value.Count(row => row.Status == "open");
            var today = QualitySupport.Today(Timezone);
            _overdueCorrectiveActions = correctiveActions.Value.Count(row =>
                row.Status == "open" && string.CompareOrdinal(row.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), today) < 0);
        }
        else
        {
            _problem = !plans.Ok ? plans.Problem
                : !inspections.Ok ? inspections.Problem
                : !nonconformances.Ok ? nonconformances.Problem
                : correctiveActions.Problem;
        }

        _loading = false;
    }
}
