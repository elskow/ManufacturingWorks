using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Integrations;

internal static class IntegrationWebhookHelpers
{
    public const string TableClass = "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:text-left [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected";

    public static bool IsAllEvents(WebhookSubscription subscription) =>
        subscription.EventTypes.Contains("*", StringComparer.Ordinal);

    public static string ModuleLabel(string module) => module switch
    {
        "MasterData" => UiText.T("Master data"),
        _ => Display.Label(module)
    };

    public static string EventLabel(string eventType)
    {
        if (string.IsNullOrWhiteSpace(eventType))
        {
            return "";
        }

        if (eventType == "*")
        {
            return UiText.T("All events");
        }

        if (eventType.Contains(':'))
        {
            eventType = eventType[(eventType.LastIndexOf(':') + 1)..];
        }

        var words = new List<string>();
        var start = 0;

        for (var index = 1; index < eventType.Length; index++)
        {
            var current = eventType[index];
            var previous = eventType[index - 1];
            var nextIsLower = index + 1 < eventType.Length && char.IsLower(eventType[index + 1]);

            if (char.IsUpper(current) && (char.IsLower(previous) || (char.IsUpper(previous) && nextIsLower)))
            {
                words.Add(eventType[start..index]);
                start = index;
            }
        }

        words.Add(eventType[start..]);
        return string.Join(' ', words);
    }

    public static string ModuleControlId(string module) =>
        $"events-module-{new string(module.Where(character => char.IsLetterOrDigit(character)).ToArray()).ToLowerInvariant()}";

    public static bool IsAwaitingNextAttempt(string status) =>
        string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase);
}
