using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ManufacturingWorks.Platform.Integrations;

internal static class WebhookOutbound
{
    internal const string ClientName = "webhooks";

    internal static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        bool development,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        IPAddress[] addresses;

        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        }

        var candidates = development
            ? addresses
            : addresses.Where(WebhookUrlPolicy.IsPublic).ToArray();

        if (candidates.Length == 0)
        {
            throw new HttpRequestException("The webhook host does not resolve to a permitted public address.");
        }

        Exception? failure = null;

        foreach (var target in candidates)
        {
            var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(target, context.DnsEndPoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (OperationCanceledException)
            {
                socket.Dispose();
                throw;
            }
            catch (Exception exception)
            {
                socket.Dispose();
                failure = exception;
            }
        }

        throw new HttpRequestException("The webhook host could not be reached.", failure);
    }
}

internal sealed record WebhookSendResult(bool Success, int? ResponseStatus, string? Error, bool Retryable = true);

internal sealed class WebhookSender(IHttpClientFactory clients)
{
    internal async Task<WebhookSendResult> SendAsync(
        WebhookSubscription subscription,
        WebhookDelivery delivery,
        CancellationToken cancellationToken)
    {
        byte[] body;

        try
        {
            body = Envelope(delivery);
        }
        catch (JsonException)
        {
            return new WebhookSendResult(false, null, "The event payload is not valid JSON.", false);
        }

        if (!Uri.TryCreate(subscription.Url, UriKind.Absolute, out var endpoint))
        {
            return new WebhookSendResult(false, null, "The subscription URL is not valid.", false);
        }

        var signature = Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(subscription.Secret), body)).ToLowerInvariant();

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(body),
        };

        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-ManufacturingWorks-Event", delivery.EventType);
        request.Headers.TryAddWithoutValidation("X-ManufacturingWorks-Event-Id", delivery.EventId.ToString());
        request.Headers.TryAddWithoutValidation("X-ManufacturingWorks-Delivery", delivery.Id.ToString());
        request.Headers.TryAddWithoutValidation(
            "X-ManufacturingWorks-Timestamp",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("X-ManufacturingWorks-Signature", $"sha256={signature}");

        if (!string.IsNullOrWhiteSpace(delivery.CorrelationId))
        {
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", delivery.CorrelationId);
        }

        try
        {
            using var response = await clients
                .CreateClient(WebhookOutbound.ClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var status = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                return new WebhookSendResult(true, status, null);
            }

            var reason = string.IsNullOrWhiteSpace(response.ReasonPhrase)
                ? $"HTTP {status}"
                : $"HTTP {status} {response.ReasonPhrase}";

            return new WebhookSendResult(false, status, reason);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WebhookSendResult(false, null, "The request timed out.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new WebhookSendResult(false, null, exception.Message);
        }
    }

    private static byte[] Envelope(WebhookDelivery delivery)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", delivery.EventId);
            writer.WriteString("type", delivery.EventType);
            writer.WriteString("module", delivery.Module);
            writer.WriteString("occurredAt", delivery.OccurredAt);
            writer.WriteString("correlationId", delivery.CorrelationId);
            writer.WritePropertyName("data");
            using var payload = JsonDocument.Parse(delivery.Payload);
            payload.RootElement.WriteTo(writer);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }
}
