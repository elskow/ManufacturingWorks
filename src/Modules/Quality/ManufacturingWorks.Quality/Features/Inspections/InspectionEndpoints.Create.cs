using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionEndpoints
{
    internal static async Task<IResult> Create(
        CreateInspectionRequest body,
        QualityDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IQualitySourceEventReader sourceEvents,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Inspect);
        var tenantId = session.RequiredTenantId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var sourceType = QualitySourceTypes.EnsureKnown(body.SourceType, "QUALITY_SOURCE_INVALID");
        var sourceEventId = Format.Text(
            body.SourceEventId,
            "sourceEventId",
            128,
            true,
            "PLATFORM_SETTING_VALUE_INVALID");
        var sourceDocumentId = body.SourceDocumentId;
        var lotId = body.LotId;
        var quantity = body.Quantity;
        var selectedEventId = Guid.TryParse(sourceEventId, out var parsedEventId) ? parsedEventId : (Guid?)null;

        if (selectedEventId is not null || sourceDocumentId is not null)
        {
            if (selectedEventId is not { } resolvedEventId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "A selected source event requires its event identifier.",
                    new Dictionary<string, string> { ["sourceEventId"] = "Choose a held source event." });
            }

            var sourceEvent = await sourceEvents.Find(
                body.LegalEntityId,
                body.ItemId,
                QualitySourceTypes.ToContract(sourceType),
                resolvedEventId,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "The selected source event is not a quality-held receipt, production output, or sales return for this item and legal entity.",
                    new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });

            if (sourceDocumentId is { } providedDocument && sourceEvent.SourceDocumentId != providedDocument)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "The selected source event belongs to another source document.",
                    new Dictionary<string, string> { ["sourceDocumentId"] = providedDocument.ToString() });
            }

            if (lotId is { } providedLot && sourceEvent.LotId != providedLot)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "The selected source event belongs to another lot.",
                    new Dictionary<string, string> { ["lotId"] = sourceEvent.LotId?.ToString() ?? "none" });
            }

            if (quantity is not null)
            {
                var (requestedQuantity, requestedUom) = QualityFormat.ParsePositiveQuantity(quantity, "quantity");

                if (requestedQuantity != Math.Round(sourceEvent.Quantity, 6, MidpointRounding.AwayFromZero)
                    || !string.Equals(requestedUom, sourceEvent.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_SOURCE_INVALID,
                        "The selected source event supplies the inspected quantity and unit.",
                        new Dictionary<string, string>
                        {
                            ["quantity"] = $"{QualityFormat.Plain(sourceEvent.Quantity)} {sourceEvent.Uom}",
                        });
                }
            }

            sourceEventId = resolvedEventId.ToString();
            sourceDocumentId = sourceEvent.SourceDocumentId;
            lotId = sourceEvent.LotId;
            quantity = new QuantityPayload(QualityFormat.Plain(sourceEvent.Quantity), sourceEvent.Uom);
        }
        else if (quantity is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "A legacy source reference requires the received quantity and its unit.",
                new Dictionary<string, string> { ["quantity"] = "Required." });
        }

        var duplicate = await database.Inspections
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.SourceType == sourceType
                    && x.SourceEventId == sourceEventId,
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DUPLICATE_INSPECTION,
                "An inspection already exists for this source event.",
                new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });
        }

        var inspection = await InspectionOpener.OpenAsync(
            database,
            items,
            legalEntities,
            numbering,
            auditTrail,
            tenantId,
            session.UserId,
            correlationId,
            now,
            new OpenInspectionCommand(
                body.LegalEntityId,
                body.ItemId,
                sourceType,
                sourceEventId,
                sourceDocumentId,
                lotId,
                quantity,
                body.InspectionPlanId),
            cancellationToken);

        context.SetVersionHeader(inspection.Version);
        return Results.Created(
            $"/api/v1/inspections/{inspection.Id}",
            InspectionViews.View(inspection, []));
    }
}
