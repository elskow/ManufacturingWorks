using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Deliveries;

public partial class DeliveryShipmentPanel
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Parameter, EditorRequired] public DeliveryRequest Delivery { get; set; } = default!;

    [Parameter] public EventCallback OnChanged { get; set; }

    private Shipment? _shipment;
    private Guid? _appliedDeliveryId;
    private Guid? _loadedShipmentId;
    private int _loadedShipmentVersion;
    private bool _loading;
    private bool _busy;
    private ApiProblem? _problem;
    private ApiProblem? _formProblem;
    private string? _success;
    private string _createIdempotencyKey = Guid.NewGuid().ToString("N");
    private string _newCarrier = "";
    private string _newTracking = "";
    private string _newEstimated = "";
    private bool _showEditForm;
    private string _editCarrier = "";
    private string _editTracking = "";
    private string _editEstimated = "";
    private string _cancelReason = "";
    private string _eventOccurredAt = "";
    private string _eventStatus = "";
    private string _eventLocation = "";
    private string _eventDescription = "";
    private bool _showProofForm;
    private bool _showProofEditForm;
    private string _proofRecipient = "";
    private string _proofReceivedAt = "";
    private string _proofSignature = "";
    private string _proofNote = "";
    private string _proofPhoto = "";
    private string _proofDocument = "";

    private bool _canManage => Session.HasPermission("sales.delivery.manage");

    private bool CanCreate => _canManage
        && Delivery.Status != "cancelled"
        && !_loading
        && (_shipment is null || _shipment.Status == "cancelled");

    protected override async Task OnParametersSetAsync()
    {
        if (_appliedDeliveryId != Delivery.Id)
        {
            _appliedDeliveryId = Delivery.Id;
            _shipment = null;
            _loadedShipmentId = null;
            _loadedShipmentVersion = 0;
            _problem = null;
            _formProblem = null;
            _success = null;
            _createIdempotencyKey = Guid.NewGuid().ToString("N");
            _newCarrier = Delivery.Carrier ?? "";
            _newTracking = Delivery.TrackingNumber ?? "";
            _newEstimated = "";
            _showEditForm = false;
            _cancelReason = "";
            _eventOccurredAt = "";
            _eventStatus = "";
            _eventLocation = "";
            _eventDescription = "";
            _showProofForm = false;
            _showProofEditForm = false;
            _proofRecipient = Delivery.ShipTo?.Name ?? "";
            _proofReceivedAt = FormatInput(DateTimeOffset.UtcNow);
            _proofSignature = "";
            _proofNote = "";
            _proofPhoto = "";
            _proofDocument = "";
        }

        var summary = Delivery.Shipment;

        if (summary is null)
        {
            if (_shipment is not null && _shipment.Status == "cancelled")
            {
                return;
            }

            _shipment = null;
            _loadedShipmentId = null;
            _loadedShipmentVersion = 0;
            return;
        }

        if (_loadedShipmentId == summary.Id
            && _shipment is not null
            && _shipment.Version >= summary.Version)
        {
            return;
        }

        await LoadShipmentAsync(summary.Id);
    }

    private async Task LoadShipmentAsync(Guid shipmentId)
    {
        _loading = true;
        var result = await Api.GetAsync<Shipment>($"shipments/{shipmentId}");
        _loading = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
    }

    private void ApplyShipment(Shipment shipment)
    {
        _shipment = shipment;
        _loadedShipmentId = shipment.Id;
        _loadedShipmentVersion = shipment.Version;
    }

    private async Task CreateShipmentAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (string.IsNullOrWhiteSpace(_newCarrier))
        {
            _formProblem = Missing("carrier", UiText.T("Enter a carrier."));
            return;
        }

        if (!TryOptionalTimestamp(_newEstimated, "estimatedDeliveryAt", UiText.T("Enter a valid estimated delivery time."), out var estimated))
        {
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Shipment>(
            $"deliveries/{Delivery.Id}/shipments",
            new
            {
                carrier = _newCarrier.Trim(),
                trackingNumber = NullIfBlank(_newTracking),
                estimatedDeliveryAt = estimated,
            },
            idempotencyKey: _createIdempotencyKey,
            ifMatch: Delivery.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _createIdempotencyKey = Guid.NewGuid().ToString("N");
        ApplyShipment(result.Value);
        _success = UiText.T("Shipment {0} created.", result.Value.ShipmentNumber);
        await OnChanged.InvokeAsync();
    }

    private void ToggleEditForm()
    {
        _problem = null;
        _formProblem = null;

        if (!_showEditForm && _shipment is { } shipment)
        {
            _editCarrier = shipment.Carrier;
            _editTracking = shipment.TrackingNumber ?? "";
            _editEstimated = FormatInput(shipment.EstimatedDeliveryAt);
        }

        _showEditForm = !_showEditForm;
    }

    private async Task SaveShipmentAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (_shipment is not { } shipment)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_editCarrier))
        {
            _formProblem = Missing("carrier", UiText.T("Enter a carrier."));
            return;
        }

        if (!TryOptionalTimestamp(_editEstimated, "estimatedDeliveryAt", UiText.T("Enter a valid estimated delivery time."), out var estimated))
        {
            return;
        }

        _busy = true;
        var result = await Api.PatchAsync<Shipment>(
            $"shipments/{shipment.Id}",
            new
            {
                carrier = _editCarrier.Trim(),
                trackingNumber = NullIfBlank(_editTracking),
                estimatedDeliveryAt = estimated,
            },
            shipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
        _showEditForm = false;
        _success = UiText.T("Shipment {0} updated.", result.Value.ShipmentNumber);
        await OnChanged.InvokeAsync();
    }

    private async Task DispatchAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (_shipment is not { } shipment)
        {
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Shipment>(
            $"shipments/{shipment.Id}/dispatch",
            null,
            ifMatch: shipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
        _showEditForm = false;
        _success = UiText.T("Shipment {0} dispatched.", result.Value.ShipmentNumber);
        await OnChanged.InvokeAsync();
    }

    private async Task CancelShipmentAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (_shipment is not { } shipment)
        {
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Shipment>(
            $"shipments/{shipment.Id}/cancel",
            new { reason = NullIfBlank(_cancelReason) },
            ifMatch: shipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
        _cancelReason = "";
        _success = UiText.T("Shipment {0} cancelled.", result.Value.ShipmentNumber);
        await OnChanged.InvokeAsync();
    }

    private async Task RecordEventAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (_shipment is not { } shipment)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_eventStatus))
        {
            _formProblem = Missing("status", UiText.T("Enter a tracking status."));
            return;
        }

        if (!TryOptionalTimestamp(_eventOccurredAt, "occurredAt", UiText.T("Enter a valid event time."), out var occurredAt))
        {
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Shipment>(
            $"shipments/{shipment.Id}/events",
            new
            {
                occurredAt,
                status = _eventStatus.Trim(),
                location = NullIfBlank(_eventLocation),
                description = NullIfBlank(_eventDescription),
            },
            ifMatch: shipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
        _eventOccurredAt = "";
        _eventStatus = "";
        _eventLocation = "";
        _eventDescription = "";
        _success = UiText.T("Tracking event recorded.");
        await OnChanged.InvokeAsync();
    }

    private void OpenProofForm()
    {
        _problem = null;
        _formProblem = null;
        _showProofEditForm = false;
        _showProofForm = true;
        _proofRecipient = string.IsNullOrWhiteSpace(_proofRecipient)
            ? Delivery.ShipTo?.Name ?? ""
            : _proofRecipient;
        _proofReceivedAt = FormatInput(DateTimeOffset.UtcNow);
        _proofSignature = "";
        _proofNote = "";
        _proofPhoto = "";
        _proofDocument = "";
    }

    private void CloseProofForm()
    {
        _showProofForm = false;
        _formProblem = null;
    }

    private async Task DeliverAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (_shipment is not { } shipment)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_proofRecipient))
        {
            _formProblem = Missing("recipientName", UiText.T("Enter the recipient name."));
            return;
        }

        if (!TryRequiredTimestamp(_proofReceivedAt, "receivedAt", UiText.T("Enter the received time."), out var receivedAt))
        {
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Shipment>(
            $"shipments/{shipment.Id}/proof-of-delivery",
            new
            {
                recipientName = _proofRecipient.Trim(),
                receivedAt,
                signatureText = NullIfBlank(_proofSignature),
                note = NullIfBlank(_proofNote),
                photoReference = NullIfBlank(_proofPhoto),
                documentReference = NullIfBlank(_proofDocument),
            },
            ifMatch: shipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
        _showProofForm = false;
        _success = UiText.T("Proof of delivery recorded for {0}.", result.Value.ShipmentNumber);
        await OnChanged.InvokeAsync();
    }

    private void OpenProofEditForm()
    {
        _problem = null;
        _formProblem = null;

        if (_shipment?.ProofOfDelivery is not { } proof)
        {
            return;
        }

        _showProofForm = false;
        _showProofEditForm = true;
        _proofRecipient = proof.RecipientName;
        _proofReceivedAt = FormatInput(proof.ReceivedAt);
        _proofSignature = proof.SignatureText ?? "";
        _proofNote = proof.Note ?? "";
        _proofPhoto = proof.PhotoReference ?? "";
        _proofDocument = proof.DocumentReference ?? "";
    }

    private void CloseProofEditForm()
    {
        _showProofEditForm = false;
        _formProblem = null;
    }

    private async Task UpdateProofAsync()
    {
        _problem = null;
        _formProblem = null;
        _success = null;

        if (_shipment is not { } shipment)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_proofRecipient))
        {
            _formProblem = Missing("recipientName", UiText.T("Enter the recipient name."));
            return;
        }

        if (!TryRequiredTimestamp(_proofReceivedAt, "receivedAt", UiText.T("Enter the received time."), out var receivedAt))
        {
            return;
        }

        _busy = true;
        var result = await Api.PatchAsync<Shipment>(
            $"shipments/{shipment.Id}/proof-of-delivery",
            new
            {
                recipientName = _proofRecipient.Trim(),
                receivedAt,
                signatureText = NullIfBlank(_proofSignature),
                note = NullIfBlank(_proofNote),
                photoReference = NullIfBlank(_proofPhoto),
                documentReference = NullIfBlank(_proofDocument),
            },
            shipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        ApplyShipment(result.Value);
        _showProofEditForm = false;
        _success = UiText.T("Proof of delivery updated.");
        await OnChanged.InvokeAsync();
    }

    private bool TryOptionalTimestamp(
        string raw,
        string field,
        string message,
        out DateTimeOffset? timestamp)
    {
        timestamp = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!TryUtcTimestamp(raw, out var parsed))
        {
            _formProblem = Missing(field, message);
            return false;
        }

        timestamp = parsed;
        return true;
    }

    private bool TryRequiredTimestamp(
        string raw,
        string field,
        string message,
        out DateTimeOffset timestamp)
    {
        timestamp = default;

        if (string.IsNullOrWhiteSpace(raw) || !TryUtcTimestamp(raw, out timestamp))
        {
            _formProblem = Missing(field, message);
            return false;
        }

        return true;
    }

    private static bool TryUtcTimestamp(string raw, out DateTimeOffset value) =>
        DateTimeOffset.TryParse(
            raw.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out value);

    private static string FormatInput(DateTimeOffset? value) =>
        value is { } instant
            ? instant.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
            : "";

    private static string? NullIfBlank(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ApiProblem Missing(string field, string message) =>
        new(
            "PLATFORM_SETTING_VALUE_INVALID",
            message,
            400,
            new Dictionary<string, string> { [field] = message });
}
