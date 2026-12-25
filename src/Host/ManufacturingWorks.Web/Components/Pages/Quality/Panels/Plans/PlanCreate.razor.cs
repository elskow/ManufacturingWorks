using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Plans;

public partial class PlanCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public bool Compact { get; set; }

    [Parameter] public EventCallback<InspectionPlan> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    private CreatePanel? _panel;
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _planItemId;
    private string _planSourceType = "goods_receipt";
    private string _planSamplingRule = "100%";
    private int? _planSampleSize;
    private List<CharacteristicDraft> _planCharacteristics = [new()];

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private void AddPlanCharacteristic() => _planCharacteristics.Add(new CharacteristicDraft());

    private void RemovePlanCharacteristic(CharacteristicDraft characteristic) => _planCharacteristics.Remove(characteristic);

    public void Close() => _panel?.Close();

    private async Task CreatePlanAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_planItemId is null)
        {
            _problem = QualitySupport.Missing("itemId", UiText.T("Choose an item."));
            return;
        }

        if (!QualitySupport.TryCharacteristics(_planCharacteristics, out var characteristics, out var detail))
        {
            _problem = QualitySupport.Missing("characteristics", detail);
            return;
        }

        if (_planSampleSize is < 1 or > 10000)
        {
            _problem = QualitySupport.Missing("sampleSize", UiText.T("Sample size must be between 1 and 10000."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<InspectionPlan>("inspection-plans", new
        {
            itemId = _planItemId,
            legalEntityId = entityId,
            sourceType = _planSourceType,
            samplingRule = _planSamplingRule,
            sampleSize = _planSampleSize,
            characteristics
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _planSampleSize = null;
        _planCharacteristics = [new()];
        await OnCreated.InvokeAsync(result.Value);
    }
}
