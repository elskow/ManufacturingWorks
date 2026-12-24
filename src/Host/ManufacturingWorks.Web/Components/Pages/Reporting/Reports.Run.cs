using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Reporting;

public partial class Reports
{
    private async Task RunReportAsync()
    {
        _fieldErrors.Clear();
        _resultProblem = null;

        var report = SelectedReport;
        var query = new List<string>();
        var effectiveFrom = _from.Trim();
        var effectiveTo = _to.Trim();
        var effectiveAsOf = _asOf.Trim();

        if (!report.SingleEntity && AllEntitiesSelected)
        {
            var activeIds = _entities
                .Where(entity => entity.Status == "active")
                .Select(entity => entity.Id)
                .ToList();

            if (activeIds.Count == 0)
            {
                AddFieldError("legalEntityId", UiText.T("No active legal entities are authorized for this session."));
                ResetResult();
                return;
            }

            query.Add($"legalEntityIds={string.Join(",", activeIds)}");
        }
        else
        {
            if (SelectedEntityId is not { } entityId)
            {
                AddFieldError("legalEntityId", UiText.T("Choose a legal entity."));
                ResetResult();
                return;
            }

            query.Add(report.SingleEntity
                ? $"legalEntityId={entityId}"
                : $"legalEntityIds={entityId}");
        }

        switch (report.Filter)
        {
            case ReportFilter.Period:
                if (!TryDate(effectiveFrom, out var fromDate) || !TryDate(effectiveTo, out var toDate))
                {
                    AddFieldError("from", UiText.T("Enter a start date."));
                    AddFieldError("to", UiText.T("Enter an end date."));
                    ResetResult();
                    return;
                }

                if (fromDate > toDate)
                {
                    AddFieldError("from", UiText.T("The start date must be on or before the end date."));
                    ResetResult();
                    return;
                }

                effectiveFrom = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                effectiveTo = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                query.Add($"from={effectiveFrom}");
                query.Add($"to={effectiveTo}");
                break;
            case ReportFilter.AsOf:
                if (!TryDate(effectiveAsOf, out var asOfDate))
                {
                    AddFieldError("asOf", UiText.T("Enter an as-of date."));
                    ResetResult();
                    return;
                }

                effectiveAsOf = asOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                query.Add($"asOf={effectiveAsOf}");
                break;
            case ReportFilter.Lot:
                if (!Guid.TryParse(_lotId, out var lotId) || lotId == Guid.Empty)
                {
                    AddFieldError("lotId", _lotsLoading ? UiText.T("Lots are still loading.") : _lotOptions.Count == 0 ? UiText.T("No lot-tracked stock exists for this legal entity.") : UiText.T("Choose a lot."));
                    ResetResult();
                    return;
                }

                query.Add($"lotId={lotId}");
                break;
        }

        if (report.WarehouseFilter && Guid.TryParse(_warehouseId, out var warehouseId) && warehouseId != Guid.Empty)
        {
            query.Add($"warehouseId={warehouseId}");
        }

        if (report.ItemFilter && Guid.TryParse(_itemId, out var itemId) && itemId != Guid.Empty)
        {
            query.Add($"itemId={itemId}");
        }

        if (report.SupplierFilter && Guid.TryParse(_supplierId, out var supplierId) && supplierId != Guid.Empty)
        {
            query.Add($"supplierId={supplierId}");
        }

        var path = report.Statement
            ? $"reports/financial-statements/{_statement}?{string.Join("&", query)}"
            : $"reports/{report.Key}?{string.Join("&", query)}";

        _busy = true;

        if (report.Key == "lot-genealogy")
        {
            var result = await Api.GetAsync<LotGenealogyResult>(path);
            _busy = false;

            if (!result.Ok || result.Value is null)
            {
                ResetResult();
                _resultProblem = result.Problem;
                return;
            }

            _genealogy = result.Value;
            _envelope = result.Value.Envelope;
            _rows = [];
            _columns = [];
            _resultHeading = UiText.T("Lot genealogy");
            _resultStatement = "";
            _runScope = UiText.T("Lot {0}", result.Value.Lot.Code);
            _runAt = DateTimeOffset.UtcNow;
            _sortColumn = "";
            _page = 1;
            _expandedVarianceOrder = null;
            BuildGenealogyVisuals(result.Value);
            return;
        }

        var response = await Api.GetAsync<ReportResult>(path);
        _busy = false;

        if (!response.Ok || response.Value is null)
        {
            ResetResult();
            _resultProblem = response.Problem;
            return;
        }

        _genealogy = null;
        _envelope = response.Value.Envelope;
        _totalsByStatus = response.Value.TotalsByStatus;
        _totalValue = response.Value.TotalValue;
        _buckets = response.Value.Buckets;
        _reconciliation = response.Value.Reconciliation;
        _sections = response.Value.Sections;
        _totalDebit = response.Value.TotalDebit;
        _totalCredit = response.Value.TotalCredit;
        _netAmount = response.Value.NetAmount;
        _groupTotal = response.Value.Total;
        _consolidation = response.Value.Consolidation;
        _eliminations = response.Value.Eliminations;
        _kpi = response.Value.Kpi;
        _scrapKpi = response.Value.ScrapKpi;
        _openOrders = response.Value.OpenOrders;
        _yieldPercent = response.Value.YieldPercent;
        _resultStatement = report.Statement ? _statement : "";
        _resultHeading = report.Statement
            ? UiText.T("{0} · {1}", UiText.T(report.Title), StatementLabel(_statement))
            : UiText.T(report.Title);
        _runScope = report.Filter switch
        {
            ReportFilter.Period => UiText.T("Period {0} → {1}", effectiveFrom, effectiveTo),
            ReportFilter.AsOf => UiText.T("As of {0}", effectiveAsOf),
            _ => UiText.T("As of {0}", response.Value.Envelope.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        };

        if (_consolidation == false && !string.IsNullOrWhiteSpace(_eliminations))
        {
            _runScope += _eliminations == "none"
                ? UiText.T(" · Not consolidated · no eliminations")
                : UiText.T(" · Not consolidated · eliminations {0}", _eliminations);
        }

        if (report.Key == "production-variance")
        {
            _runScope += UiText.T(" · Residual WIP posts to the variance account on close");
        }

        if (_kpi is { } kpiDefinition)
        {
            _runScope += UiText.T(" · KPI {0} v{1}", kpiDefinition.Code, kpiDefinition.Version);
        }

        if (SelectedReport.WarehouseFilter && _warehouseOptions.FirstOrDefault(option => option.Id.ToString() == _warehouseId) is { } warehouseFilter)
        {
            _runScope += UiText.T(" · Warehouse {0}", warehouseFilter.Label);
        }

        if (SelectedReport.ItemFilter && _itemOptions.FirstOrDefault(option => option.Id.ToString() == _itemId) is { } itemFilter)
        {
            _runScope += UiText.T(" · Item {0}", itemFilter.Label);
        }

        if (SelectedReport.SupplierFilter && _supplierOptions.FirstOrDefault(option => option.Id.ToString() == _supplierId) is { } supplierFilter)
        {
            _runScope += UiText.T(" · Supplier {0}", supplierFilter.Label);
        }

        _runAt = DateTimeOffset.UtcNow;

        var element = report.Statement ? response.Value.Lines : response.Value.Rows;

        _rows = element is { } rows && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().ToList()
            : [];
        _columns = ColumnsFor(report.Key);
        _sortColumn = "";
        _sortDescending = false;
        _page = 1;
        _expandedVarianceOrder = null;

        BuildVisuals();
    }
}
