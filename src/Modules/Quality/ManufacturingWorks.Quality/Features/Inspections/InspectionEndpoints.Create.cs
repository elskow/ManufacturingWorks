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
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IQualitySourceEventReader sourceEvents,
        ILotContextReader lotContexts,
        IUomConverter uomConverter,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.Demand(QualityPermissions.InspectionRecord, body.LegalEntityId, cancellationToken);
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
            RejectionCodes.QUALITY_SOURCE_INVALID);
        var selectedEventId = Guid.TryParse(sourceEventId, out var parsedEventId) ? parsedEventId : (Guid?)null;

        if (selectedEventId is { } canonicalEventId)
        {
            sourceEventId = canonicalEventId.ToString();
        }

        var sourceDocumentId = body.SourceDocumentId;
        var lotId = body.LotId;
        var quantity = body.Quantity;

        var existing = await database.Inspections
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SourceType == sourceType
                    && x.SourceEventId == sourceEventId
                    && x.ReinspectionOfInspectionId == null,
                cancellationToken);

        if (existing is not null)
        {
            var matchesScope = existing.ItemId == body.ItemId
                && existing.LegalEntityId == body.LegalEntityId
                && (body.InspectionPlanId is null || body.InspectionPlanId == existing.InspectionPlanId)
                && (sourceDocumentId is null || sourceDocumentId == existing.SourceDocumentId)
                && (lotId is null || lotId == existing.LotId);

            if (matchesScope && quantity is not null)
            {
                var (suppliedQuantity, suppliedUom) = QualityFormat.ParsePositiveQuantity(quantity, "quantity");
                matchesScope = existing.Quantity is { } existingQuantity
                    && Math.Round(existingQuantity, 6, MidpointRounding.AwayFromZero) == suppliedQuantity
                    && (suppliedUom.Length == 0
                        || string.Equals(existing.Uom, suppliedUom, StringComparison.OrdinalIgnoreCase));
            }

            if (!matchesScope)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DUPLICATE_INSPECTION,
                    "An inspection already exists for this source event with different values.",
                    new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });
            }

            await scopeAuthorizer.Demand(QualityPermissions.InspectionRecord, existing.LegalEntityId, cancellationToken);
            context.SetVersionHeader(existing.Version);
            return Results.Ok(await InspectionViews.LoadViewAsync(
                database,
                items,
                uomConverter,
                tenantId,
                existing,
                cancellationToken));
        }

        if (selectedEventId is { } resolvedEventId)
        {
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
        else
        {
            if (sourceDocumentId is null || lotId is null)
            {
                var fields = new Dictionary<string, string>();

                if (sourceDocumentId is null)
                {
                    fields["sourceDocumentId"] = "Required for a legacy or offline source reference.";
                }

                if (lotId is null)
                {
                    fields["lotId"] = "Required for a legacy or offline source reference.";
                }

                throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "A legacy source reference requires the source document and lot.",
                    fields);
            }

            var (legacyQuantity, legacyUom) = QualityFormat.ParsePositiveQuantity(quantity, "quantity");
            quantity = new QuantityPayload(QualityFormat.Plain(legacyQuantity), legacyUom);
        }

        var (checkedQuantity, checkedUom) = QualityFormat.ParsePositiveQuantity(quantity, "quantity");

        if (lotId is { } checkedLot)
        {
            await QualityLots.EnsureStockQuantityAsync(
                lotContexts,
                uomConverter,
                tenantId,
                body.LegalEntityId,
                body.ItemId,
                checkedLot,
                checkedQuantity,
                checkedUom,
                "lotId",
                cancellationToken);
        }

        var opened = await InspectionOpener.OpenAsync(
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

        if (!opened.Created)
        {
            var replay = opened.Inspection;

            if (replay.ItemId != body.ItemId || replay.LegalEntityId != body.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DUPLICATE_INSPECTION,
                    "An inspection already exists for this source event with different values.",
                    new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });
            }

            context.SetVersionHeader(replay.Version);
            return Results.Ok(await InspectionViews.LoadViewAsync(
                database,
                items,
                uomConverter,
                tenantId,
                replay,
                cancellationToken));
        }

        var inspection = opened.Inspection;
        context.SetVersionHeader(inspection.Version);
        return Results.Created(
            $"/api/v1/inspections/{inspection.Id}",
            await InspectionViews.LoadViewAsync(
                database,
                items,
                uomConverter,
                tenantId,
                inspection,
                cancellationToken));
    }
}
