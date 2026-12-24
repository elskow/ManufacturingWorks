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
    private string QuantityAggregateText((decimal? Value, string Uom, bool Mixed) aggregate)
    {
        if (aggregate.Mixed)
        {
            return UiText.T("Multiple units");
        }

        if (aggregate.Value is null)
        {
            return "—";
        }

        return aggregate.Uom.Length == 0
            ? Display.Number(aggregate.Value.Value)
            : FormatQuantity(aggregate.Value.Value, aggregate.Uom);
    }

    private (List<(string OrderNumber, string ItemCode, decimal Planned, decimal Output, decimal OutputVariance)> Rows, string Uom, bool Mixed) CommonUnitRows(string plannedPath, string outputPath)
    {
        var rows = new List<(string OrderNumber, string ItemCode, decimal Planned, decimal Output, decimal OutputVariance, string Uom)>();

        foreach (var row in _rows)
        {
            if (TryGet(row, plannedPath, out var plannedElement)
                && TryGet(row, outputPath, out var outputElement)
                && TryQuantity(plannedElement, out var planned, out var plannedUom)
                && TryQuantity(outputElement, out var output, out _)
                && !string.IsNullOrWhiteSpace(plannedUom)
                && plannedUom != "mixed")
            {
                var variance = output - planned;
                rows.Add((TextValue(row, "orderNumber"), TextValue(row, "itemCode"), planned, output, variance, plannedUom));
            }
        }

        var uom = rows
            .GroupBy(row => row.Uom, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault() ?? "";

        var mixed = rows.Select(row => row.Uom).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

        if (uom.Length == 0)
        {
            return ([], "", false);
        }

        var filtered = rows
            .Where(row => string.Equals(row.Uom, uom, StringComparison.OrdinalIgnoreCase))
            .Select(row => (row.OrderNumber, row.ItemCode, row.Planned, row.Output, row.OutputVariance))
            .ToList();

        return (filtered, uom, mixed);
    }

    private List<JsonElement> OrderedRows()
    {
        var rows = _rows.AsEnumerable();

        if (_sortColumn.Length > 0 && _columns.Any(column => column.Path == _sortColumn))
        {
            var path = _sortColumn;
            var comparer = Comparer<JsonElement>.Create((left, right) => CompareCells(left, right, path));
            rows = _sortDescending
                ? rows.OrderByDescending(row => row, comparer)
                : rows.OrderBy(row => row, comparer);
        }

        return rows.ToList();
    }

    private List<JsonElement> PageRows(List<JsonElement> ordered)
    {
        var pageCount = PageCount(ordered);
        if (_page > pageCount)
        {
            _page = pageCount;
        }

        var start = (_page - 1) * PageSize;
        return ordered.Skip(start).Take(PageSize).ToList();
    }

    private int PageCount(List<JsonElement> ordered) => Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)PageSize));

    private void SortBy(string field)
    {
        if (_sortColumn == field)
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _sortColumn = field;
            _sortDescending = false;
        }

        _page = 1;
    }

    private void PreviousPage()
    {
        if (_page > 1)
        {
            _page--;
        }
    }

    private void NextPage()
    {
        if (_page < PageCount(OrderedRows()))
        {
            _page++;
        }
    }

    private static int CompareCells(JsonElement left, JsonElement right, string path)
    {
        var hasLeft = TryGet(left, path, out var leftValue);
        var hasRight = TryGet(right, path, out var rightValue);

        if (!hasLeft && !hasRight)
        {
            return 0;
        }

        if (!hasLeft)
        {
            return -1;
        }

        if (!hasRight)
        {
            return 1;
        }

        if (TryNumericValue(leftValue, out var leftNumber) && TryNumericValue(rightValue, out var rightNumber))
        {
            return leftNumber.CompareTo(rightNumber);
        }

        return string.Compare(Raw(leftValue), Raw(rightValue), StringComparison.OrdinalIgnoreCase);
    }

    private string Cell(JsonElement row, ReportColumn column) =>
        TryGet(row, column.Path, out var value) ? FormatValue(value, column) : "";

    private string FormatValue(JsonElement value, ReportColumn column)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "";
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            if (TryMoney(value, out var amount, out var currency))
            {
                return FormatMoney(amount, string.IsNullOrWhiteSpace(currency) ? _envelope?.Currency : currency);
            }

            if (TryQuantity(value, out var quantity, out var uom))
            {
                return FormatQuantity(quantity, uom);
            }

            return Raw(value);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? "";

            if (column.Path is "occurredAt" or "postedAt" or "createdAt" or "completedAt" or "lastRecordedAt"
                or "countedAt" or "expiresAt" or "lastMovementAt"
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
            {
                return Display.TimestampInZone(timestamp, CurrentTimezone);
            }

            if (column.Path is "movementType" or "direction" or "sourceType" or "sourceModule" or "exclusionReason" or "accountType" or "normalBalance" or "kind")
            {
                return Display.Label(text);
            }

            if (column.Path == "bucket")
            {
                return BucketLabel(text);
            }

            if (column.Path == "lastReceiptDate" && text.Length == 0)
            {
                return UiText.T("No receipt on record");
            }

            if (column.Header.EndsWith("%", StringComparison.Ordinal) && TryNumber(value, out var percent))
            {
                return FormatPercent(percent);
            }

            if (column.Path == "documentNumber" && Guid.TryParse(text, out _))
            {
                return text[..8];
            }

            return text;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
        {
            if (column.Header.EndsWith("%", StringComparison.Ordinal))
            {
                return FormatPercent(number);
            }

            return Display.Number(number);
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => UiText.T("Yes"),
            JsonValueKind.False => UiText.T("No"),
            _ => Raw(value),
        };
    }

    private string FormatMoney(decimal amount, string? currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return Display.Number(amount);
        }

        return Display.Money(amount, currency);
    }

    private (decimal Amount, string? Currency) SumMoney(string path)
    {
        var total = 0m;
        var currencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in _rows)
        {
            if (TryGet(row, path, out var element) && TryMoney(element, out var amount, out var currency))
            {
                total += amount;

                if (!string.IsNullOrWhiteSpace(currency))
                {
                    currencies.Add(currency);
                }
            }
        }

        if (currencies.Count == 1)
        {
            return (total, currencies.First());
        }

        return currencies.Count == 0 ? (total, _envelope?.Currency) : (total, null);
    }

    private string MoneyTotalText((decimal Amount, string? Currency) total) =>
        total.Currency is null ? UiText.T("Multiple currencies") : FormatMoney(total.Amount, total.Currency);

    private static string FormatQuantity(decimal value, string uom) =>
        uom == "mixed"
            ? UiText.T("Multiple units")
            : Display.Quantity(new QuantityValue(value.ToString("0.######", CultureInfo.InvariantCulture), uom));

    private static string SignedQuantity(decimal value, string uom)
    {
        var prefix = value > 0 ? "+" : "";
        return $"{prefix}{FormatQuantity(value, uom)}";
    }

    private static string FormatPercent(decimal value) =>
        $"{value.ToString("0.##", CultureInfo.InvariantCulture)}%";

    private static string BucketLabel(string bucket) => bucket switch
    {
        "0_30" => UiText.T("0–30 days"),
        "31_60" => UiText.T("31–60 days"),
        "61_90" => UiText.T("61–90 days"),
        "91_180" => UiText.T("91–180 days"),
        "over_180" => UiText.T("Over 180 days"),
        _ => Display.Label(bucket),
    };

    private static string SectionLabel(string section) => section.ToLowerInvariant() switch
    {
        "expense" => UiText.T("Expenses"),
        "net_income" => UiText.T("Net income"),
        "liabilities_and_equity" => UiText.T("Liabilities and equity"),
        "operating" => UiText.T("Operating"),
        "investing" => UiText.T("Investing"),
        "financing" => UiText.T("Financing"),
        "net_change_cash" => UiText.T("Net change in cash"),
        "opening_cash" => UiText.T("Opening cash"),
        "closing_cash" => UiText.T("Closing cash"),
        _ => Display.Label(section),
    };

    private static string StatementLabel(string statement) => statement switch
    {
        "income-statement" => UiText.T("Income statement"),
        "balance-sheet" => UiText.T("Balance sheet"),
        "cash-flow" => UiText.T("Cash flow"),
        _ => UiText.T("Trial balance"),
    };

    private static string StatusTone(string status) => status switch
    {
        "cancelled" or "rejected" => "danger",
        "partially_reserved" or "reserved" or "partially_delivered" => "warn",
        "delivered" or "partially_invoiced" or "invoiced" or "closed" => "success",
        "draft" => "muted",
        _ => "accent",
    };

    private static string Raw(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => UiText.T("Yes"),
        JsonValueKind.False => UiText.T("No"),
        JsonValueKind.Null => "",
        JsonValueKind.Object => Nested(value),
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Raw)),
        _ => value.GetRawText(),
    };

    private static string Nested(JsonElement value)
    {
        if (value.TryGetProperty("value", out var quantity) && value.TryGetProperty("uom", out var uom))
        {
            return $"{Raw(quantity)} {uom.GetString()}";
        }

        if (value.TryGetProperty("amount", out var amount) && value.TryGetProperty("currency", out var currency))
        {
            return $"{Raw(amount)} {currency.GetString()}";
        }

        return string.Join(" · ", value.EnumerateObject().Select(property => $"{property.Name}: {Raw(property.Value)}"));
    }

    private static bool TryGet(JsonElement row, string path, out JsonElement value)
    {
        value = row;

        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        foreach (var part in path.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryNumber(JsonElement value, out decimal number)
    {
        number = 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDecimal(out number),
            JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number),
            JsonValueKind.Object when value.TryGetProperty("amount", out var amount) => TryNumber(amount, out number),
            JsonValueKind.Object when value.TryGetProperty("value", out var quantity) => TryNumber(quantity, out number),
            _ => false,
        };
    }

    private static bool TryNumericValue(JsonElement value, out decimal number)
    {
        if (TryMoney(value, out number, out _))
        {
            return true;
        }

        if (TryQuantity(value, out number, out _))
        {
            return true;
        }

        return TryNumber(value, out number);
    }

    private static bool TryMoney(JsonElement value, out decimal amount, out string currency)
    {
        amount = 0;
        currency = "";

        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("amount", out var amountElement)
            || !TryNumber(amountElement, out amount))
        {
            return false;
        }

        if (value.TryGetProperty("currency", out var currencyElement) && currencyElement.ValueKind == JsonValueKind.String)
        {
            currency = currencyElement.GetString() ?? "";
        }

        return true;
    }

    private static bool TryQuantity(JsonElement value, out decimal quantity, out string uom)
    {
        quantity = 0;
        uom = "";

        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("value", out var valueElement)
            || !TryNumber(valueElement, out quantity))
        {
            return false;
        }

        if (value.TryGetProperty("uom", out var uomElement) && uomElement.ValueKind == JsonValueKind.String)
        {
            uom = uomElement.GetString() ?? "";
        }

        return true;
    }

    private static IEnumerable<JsonElement> ArrayOf(JsonElement? element) =>
        element is { } value && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static string TextValue(JsonElement element, string path) =>
        TryGet(element, path, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : value.ValueKind == JsonValueKind.Number
                ? value.GetRawText()
                : "";

    private static int IntValue(JsonElement element, string path) =>
        TryGet(element, path, out var value) && TryNumber(value, out var number) ? (int)number : 0;

    private static bool IsStatusColumn(ReportColumn column) =>
        string.Equals(column.Header, "Status", StringComparison.OrdinalIgnoreCase);

    private bool IsNumericColumn(ReportColumn column)
    {
        foreach (var row in _rows)
        {
            if (TryGet(row, column.Path, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return TryNumericValue(value, out _);
            }
        }

        return false;
    }

    private static bool IsIdentifierColumn(ReportColumn column) => column.Header is
        "Item" or "Lot" or "Order" or "Delivery" or "Invoice" or "Document" or "Account" or "Supplier" or "Customer" or "Warehouse" or "Location";

    private static bool IsNumericValue(JsonElement value) => TryNumericValue(value, out _);

    private static TimeZoneInfo ResolveZone(string? timeZone) =>
        !string.IsNullOrWhiteSpace(timeZone) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? zone
            : TimeZoneInfo.Utc;

    private async Task ExportCsvAsync()
    {
        if (_envelope is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var entityPart = _envelope.LegalEntityIds.Count == 1
            ? _entities.FirstOrDefault(entity => entity.Id == _envelope.LegalEntityIds[0])?.Code ?? "entity"
            : "group";
        var statementPart = _resultStatement.Length > 0 ? $"-{_resultStatement}" : "";
        var fileName = $"{SelectedReport.Key}{statementPart}-{Slug(entityPart)}-{now:yyyyMMdd-HHmmss}.csv";

        var metadata = new List<IReadOnlyList<string>>
        {
            new[] { UiText.T("Report"), _resultHeading },
            new[] { UiText.T("Legal entities"), EntityCodes(_envelope.LegalEntityIds) },
            new[] { UiText.T("Currency"), CurrencyText(_envelope) },
            new[] { UiText.T("Scope"), _runScope },
            new[] { UiText.T("Source"), Display.Label(_envelope.Source) },
            new[] { UiText.T("Freshness"), Display.Label(_envelope.Freshness) },
            new[] { UiText.T("Generated"), Display.Timestamp(_runAt ?? now) },
        };

        foreach (var metric in _metrics)
        {
            metadata.Add([metric.Label, metric.Detail is { Length: > 0 } ? $"{metric.Value} ({metric.Detail})" : metric.Value]);
        }

        var content = CsvExport.Build([UiText.T("Field"), UiText.T("Value")], metadata);

        if (_genealogy is { } genealogy)
        {
            var headers = new List<string> { UiText.T("Relation"), UiText.T("Depth"), UiText.T("Lot"), UiText.T("Item"), UiText.T("Quantity"), UiText.T("Source"), UiText.T("Production order"), UiText.T("Created") };
            var rows = genealogy.Parents.Select(link => GenealogyCsvRow(UiText.T("Parent"), link))
                .Concat(genealogy.Children.Select(link => GenealogyCsvRow(UiText.T("Child"), link)))
                .ToList();
            content += Environment.NewLine + CsvExport.Build(headers, rows).TrimStart('\uFEFF');
        }
        else if (_columns.Count > 0 && _rows.Count > 0)
        {
            var headers = _columns.Select(column => UiText.T(column.Header)).ToList();
            var rows = OrderedRows()
                .Select(row => (IReadOnlyList<string>)_columns.Select(column => Cell(row, column)).ToList())
                .ToList();
            content += Environment.NewLine + CsvExport.Build(headers, rows).TrimStart('\uFEFF');
        }

        await JS.InvokeVoidAsync("mwShell.downloadText", fileName, content, "text/csv;charset=utf-8");
    }

    private static string Slug(string value) =>
        new(value.ToLowerInvariant().Where(character => char.IsLetterOrDigit(character) || character == '-').ToArray());

    private string EntityCodes(IReadOnlyList<Guid> legalEntityIds) =>
        string.Join(", ", legalEntityIds.Select(id =>
            _entities.FirstOrDefault(x => x.Id == id) is { } entity ? entity.Code : id.ToString()[..8]));

    private static string CurrencyText(ReportEnvelope envelope) =>
        !string.IsNullOrWhiteSpace(envelope.Currency)
            ? envelope.Currency!
            : envelope.LegalEntityIds.Count > 1 ? UiText.T("Multiple currencies") : UiText.T("None");

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private string EmptyScopeMessage()
    {
        var entity = SelectedEntityId is { } id
            ? _entities.FirstOrDefault(item => item.Id == id)?.Code ?? UiText.T("this entity")
            : UiText.T("this scope");

        return SelectedReport.Filter switch
        {
            ReportFilter.Period => UiText.T("No rows for {0} between {1} and {2}.", entity, _from.Trim(), _to.Trim()),
            ReportFilter.AsOf => UiText.T("No rows for {0} as of {1}.", entity, _asOf.Trim()),
            _ => UiText.T("The report returned no row for this scope."),
        };
    }

    private async Task TryEntityAsync(Guid entityId)
    {
        _entitySelection = entityId.ToString();
        Scope.Remember(entityId);
        await RunReportAsync();
    }

    private async Task ResetRangeAsync()
    {
        if (SelectedReport.Filter == ReportFilter.AsOf)
        {
            _asOf = Today();
        }
        else
        {
            _from = YearStart();
            _to = Today();
        }

        await RunReportAsync();
    }

    private string ResetRangeLabel => SelectedReport.Filter == ReportFilter.AsOf
        ? UiText.T("Reset to today")
        : UiText.T("Reset to year to date");

    private string QuantityCell(JsonElement element, string path) =>
        TryGet(element, path, out var value) && TryQuantity(value, out var quantity, out var uom)
            ? FormatQuantity(quantity, uom)
            : "";

    private string MoneyCell(JsonElement element, string path) =>
        TryGet(element, path, out var value) && TryMoney(value, out var amount, out var currency)
            ? FormatMoney(amount, string.IsNullOrWhiteSpace(currency) ? _envelope?.Currency : currency)
            : "—";

    private bool CanResetRange => SelectedReport.Filter switch
    {
        ReportFilter.Period => _from.Trim() != YearStart() || _to.Trim() != Today(),
        ReportFilter.AsOf => _asOf.Trim() != Today(),
        _ => false,
    };

    private IEnumerable<LegalEntity> OtherActiveEntities =>
        _entities.Where(entity => entity.Status == "active" && entity.Id != SelectedEntityId).Take(3);

    private void AddFieldError(string field, string message) => _fieldErrors[field] = message;

    private string? FieldError(string field) => _fieldErrors.GetValueOrDefault(field);

    private string? FieldAriaInvalid(string field) => _fieldErrors.ContainsKey(field) ? "true" : null;

    private string? FieldAriaDescribedBy(string field) => _fieldErrors.ContainsKey(field) ? $"report-{field}-error" : null;

    private static string Today() =>
        DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string YearStart() =>
        new DateOnly(DateTime.UtcNow.Year, 1, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryDate(string raw, out DateOnly value) =>
        DateOnly.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out value);
}
