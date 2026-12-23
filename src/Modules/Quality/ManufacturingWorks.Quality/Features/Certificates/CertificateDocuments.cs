using System.Globalization;
using System.Net;
using System.Text;

namespace ManufacturingWorks.Quality;

internal static class CertificateDocuments
{
    internal static string Render(
        CertificateOfAnalysis certificate,
        CertificateSnapshot snapshot,
        string? issuedBy)
    {
        var number = string.IsNullOrWhiteSpace(certificate.Number) ? "DRAFT" : certificate.Number;
        var statusClass = certificate.Status switch
        {
            CertificateStatuses.Issued => "issued",
            CertificateStatuses.Voided => "voided",
            _ => "draft",
        };
        var builder = new StringBuilder();

        builder.AppendLine("<!DOCTYPE html>");
        builder.AppendLine("<html lang=\"en\">");
        builder.AppendLine("<head>");
        builder.AppendLine("<meta charset=\"utf-8\">");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        builder.Append("<title>Certificate of Analysis ").Append(Encode(number)).AppendLine("</title>");
        builder.AppendLine("""
            <style>
              :root { color-scheme: light; }
              * { box-sizing: border-box; }
              body { margin: 0; color: #17212b; background: #f5f7f8; font: 14px/1.5 "Segoe UI", Arial, sans-serif; }
              main { width: min(960px, calc(100% - 32px)); margin: 32px auto; padding: 40px; background: #fff; border: 1px solid #d7dfe5; }
              header { display: flex; justify-content: space-between; gap: 24px; border-bottom: 2px solid #17212b; padding-bottom: 20px; }
              h1 { margin: 4px 0 0; font-size: 26px; line-height: 1.2; }
              h2 { margin: 28px 0 10px; font-size: 16px; }
              p { margin: 0; }
              .eyebrow { color: #5c6b78; font-size: 12px; font-weight: 700; letter-spacing: .08em; text-transform: uppercase; }
              .status { align-self: flex-start; border: 1px solid #9aa8b4; padding: 4px 10px; border-radius: 4px; font-size: 12px; font-weight: 700; text-transform: uppercase; white-space: nowrap; }
              .status.issued { border-color: #2d7a4f; color: #225e3d; background: #edf8f1; }
              .status.voided { border-color: #a33b3b; color: #8b2d2d; background: #fdf0f0; }
              .status.draft { border-color: #b7791f; color: #80530e; background: #fff8e7; }
              .grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 14px 28px; margin-top: 24px; }
              .fact span { display: block; color: #5c6b78; font-size: 11px; font-weight: 700; letter-spacing: .06em; text-transform: uppercase; }
              .fact strong { display: block; margin-top: 2px; font-size: 14px; overflow-wrap: anywhere; }
              .mono { font-family: "SFMono-Regular", Consolas, "Liberation Mono", monospace; }
              table { width: 100%; border-collapse: collapse; font-size: 12px; }
              th, td { border: 1px solid #d7dfe5; padding: 7px 8px; text-align: left; vertical-align: top; overflow-wrap: anywhere; }
              th { background: #f0f4f6; color: #42505c; font-size: 11px; text-transform: uppercase; letter-spacing: .04em; }
              .observation { white-space: pre-wrap; }
              .pass { color: #225e3d; font-weight: 700; }
              .fail { color: #8b2d2d; font-weight: 700; }
              .notice { margin-top: 24px; padding: 12px 14px; border: 1px solid #d7dfe5; background: #f7f9fa; }
              .notice.voided { border-color: #c77b7b; background: #fdf0f0; }
              .signature { display: grid; grid-template-columns: 1fr 1fr; gap: 28px; margin-top: 32px; }
              .signature-line { border-top: 1px solid #17212b; padding-top: 6px; margin-top: 42px; font-size: 12px; color: #5c6b78; }
              .hint { color: #5c6b78; font-size: 11px; }
              footer { margin-top: 28px; color: #5c6b78; font-size: 11px; }
              @media (max-width: 640px) { main { padding: 22px; margin: 16px auto; } header, .signature { display: block; } .grid { grid-template-columns: 1fr; } .status { display: inline-block; margin-top: 12px; } }
              @media print { body { background: #fff; } main { width: auto; margin: 0; border: 0; padding: 0; } }
            </style>
            """);
        builder.AppendLine("</head>");
        builder.AppendLine("<body>");
        builder.AppendLine("<main>");
        builder.AppendLine("<header>");
        builder.AppendLine("<div>");
        builder.AppendLine("<p class=\"eyebrow\">Certificate of Analysis</p>");
        builder.Append("<h1>").Append(Encode(number)).AppendLine("</h1>");
        builder.AppendLine("</div>");
        builder.Append("<div class=\"status ").Append(statusClass).Append("\">").Append(Encode(certificate.Status)).AppendLine("</div>");
        builder.AppendLine("</header>");

        builder.AppendLine("<section class=\"grid\" aria-label=\"Certificate details\">");
        AppendFact(builder, "Legal entity", snapshot.LegalEntityName);
        AppendFact(builder, "Item", $"{snapshot.ItemCode} · {snapshot.ItemName}");
        AppendFact(builder, "Lot", string.IsNullOrWhiteSpace(snapshot.LotCode) ? "Not recorded" : snapshot.LotCode);
        AppendFact(builder, "Inspection", snapshot.InspectionNumber);
        AppendFact(builder, "Issued at", Timestamp(certificate.IssuedAt));
        AppendFact(builder, "Issued by", issuedBy ?? certificate.IssuedByUserId?.ToString() ?? "Not issued");
        builder.AppendLine("</section>");

        if (certificate.Status == CertificateStatuses.Voided)
        {
            builder.AppendLine("<section class=\"notice voided\" aria-label=\"Void details\">");
            builder.Append("<p><strong>Voided</strong> ").Append(Encode(Timestamp(certificate.VoidedAt))).AppendLine("</p>");
            builder.Append("<p>Reason: ").Append(Encode(string.IsNullOrWhiteSpace(certificate.VoidReason) ? "—" : certificate.VoidReason)).AppendLine("</p>");
            builder.AppendLine("</section>");
        }

        builder.AppendLine("<h2>Inspection results</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>Sample</th><th>Characteristic</th><th>Type</th><th>UOM</th><th>Limits</th><th>Measured</th><th>Observation</th><th>Equipment</th><th>Result</th></tr></thead>");
        builder.AppendLine("<tbody>");

        foreach (var result in snapshot.Results)
        {
            var limits = result.LowerLimit is null && result.UpperLimit is null
                ? "—"
                : $"{result.LowerLimit ?? "—"} – {result.UpperLimit ?? "—"}";
            var measured = string.IsNullOrWhiteSpace(result.MeasuredValue)
                ? "—"
                : string.IsNullOrWhiteSpace(result.Uom)
                    ? result.MeasuredValue
                    : $"{result.MeasuredValue} {result.Uom}";
            var observation = string.IsNullOrWhiteSpace(result.Observation) ? "—" : result.Observation;

            builder.AppendLine("<tr>");
            builder.Append("<td>").Append(Encode($"S{result.SampleNumber}")).AppendLine("</td>");
            builder.Append("<td class=\"mono\">").Append(Encode(result.CharacteristicCode)).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(result.CharacteristicType)).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(OrDash(result.Uom))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(limits)).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(measured)).AppendLine("</td>");
            builder.Append("<td class=\"observation\">").Append(Encode(observation)).AppendLine("</td>");
            builder.Append("<td class=\"mono\">").Append(Encode(OrDash(result.EquipmentCode))).AppendLine("</td>");
            builder.Append("<td class=\"").Append(result.Passed ? "pass" : "fail").Append("\">").Append(result.Passed ? "Pass" : "Fail").AppendLine("</td>");
            builder.AppendLine("</tr>");
        }

        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");

        builder.AppendLine("<h2>Measuring equipment</h2>");
        builder.Append("<p>").Append(Encode(snapshot.EquipmentCodes.Count == 0 ? "None recorded" : string.Join(", ", snapshot.EquipmentCodes))).AppendLine("</p>");

        builder.AppendLine("<section class=\"signature\" aria-label=\"Issue signature\">");
        builder.AppendLine("<div>");
        builder.Append("<p class=\"eyebrow\">Issued by</p>");
        builder.Append("<p>").Append(Encode(certificate.Status == CertificateStatuses.Draft ? "Not issued" : issuedBy ?? certificate.IssuedByUserId?.ToString() ?? "—")).AppendLine("</p>");
        builder.Append("<p>").Append(Encode(Timestamp(certificate.IssuedAt))).AppendLine("</p>");
        builder.AppendLine("<div class=\"signature-line\">Authorized quality signature</div>");
        builder.AppendLine("</div>");
        builder.AppendLine("<div>");
        builder.Append("<p class=\"eyebrow\">Status</p>");
        builder.Append("<p>").Append(Encode(certificate.Status)).AppendLine("</p>");
        builder.Append("<p>").Append(Encode(certificate.Status == CertificateStatuses.Issued ? "Issued certificate" : certificate.Status == CertificateStatuses.Voided ? "Voided certificate" : "Draft certificate")).AppendLine("</p>");
        builder.AppendLine("<div class=\"signature-line\">Certificate control</div>");
        builder.AppendLine("</div>");
        builder.AppendLine("</section>");

        builder.AppendLine("<footer>Generated from the certified inspection snapshot. No external resources are required to print this document.</footer>");
        builder.AppendLine("</main>");
        builder.AppendLine("</body>");
        builder.AppendLine("</html>");

        return builder.ToString();
    }

    private static void AppendFact(StringBuilder builder, string label, string? value)
    {
        builder.AppendLine("<div class=\"fact\">");
        builder.Append("<span>").Append(Encode(label)).AppendLine("</span>");
        builder.Append("<strong>").Append(Encode(OrDash(value))).AppendLine("</strong>");
        builder.AppendLine("</div>");
    }

    private static string Timestamp(DateTimeOffset? value) =>
        value is null
            ? "—"
            : value.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static string OrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string Encode(string? value) =>
        WebUtility.HtmlEncode(value ?? "");
}
