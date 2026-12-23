using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierInvoicesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        SupplierInvoiceCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var requestFingerprint = Subledger.RequestFingerprint(body);
        var now = DateTimeOffset.UtcNow;

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierInvoiceCreate,
            requestFingerprint,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches the idempotency key.");

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            return Results.Ok(await ViewAsync(database, existing, true, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);
        Format.EnsureIdentifier(body.SupplierId, "supplierId");
        Subledger.EnsureDate(body.InvoiceDate, "invoiceDate");
        Subledger.EnsureDate(body.DueDate, "dueDate");

        if (body.DueDate < body.InvoiceDate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "dueDate may not precede invoiceDate.",
                new Dictionary<string, string> { ["dueDate"] = "On or after invoiceDate." });
        }

        var supplierInvoiceNumber = Subledger.RequiredText(body.SupplierInvoiceNumber, "supplierInvoiceNumber", 64);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");

        var partner = await partners.Get(tenantId, body.SupplierId, cancellationToken);

        if (!partner.IsSupplier)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner is not a supplier.");
        }

        var prepared = await PrepareLinesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            currency,
            body.Lines,
            body.PurchaseOrderId is not null || body.GoodsReceiptId is not null,
            cancellationToken);

        var duplicate = await database.SupplierInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SupplierId == body.SupplierId
                    && x.SupplierInvoiceNumber == supplierInvoiceNumber,
                cancellationToken);

        if (duplicate is not null)
        {
            if (duplicate.GrossAmount != prepared.GrossAmount
                || !string.Equals(duplicate.Currency, currency, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE,
                    "A supplier invoice with the same supplier and invoice number already exists with a different amount.",
                    new Dictionary<string, string>
                    {
                        ["supplierInvoiceId"] = duplicate.Id.ToString(),
                        ["documentNumber"] = duplicate.Number,
                    });
            }

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, duplicate.LegalEntityId, cancellationToken);

            return Results.Ok(await ViewAsync(database, duplicate, true, cancellationToken));
        }

        var invoiceId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            database,
            numbering,
            SubledgerDocuments.SupplierInvoice,
            body.LegalEntityId,
            cancellationToken);

        var invoice = new SupplierInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Number = number,
            SupplierInvoiceNumber = supplierInvoiceNumber,
            PurchaseOrderId = body.PurchaseOrderId,
            GoodsReceiptId = body.GoodsReceiptId,
            MatchReferenceId = body.MatchReferenceId ?? body.GoodsReceiptId,
            InvoiceDate = body.InvoiceDate,
            DueDate = body.DueDate,
            PaymentTermsCode = NormalizeOptional(body.PaymentTerms, "paymentTerms", 32),
            Currency = currency,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            OpenAmount = 0m,
            CorrectsInvoiceId = body.CorrectsInvoiceId,
            OverrideReason = NormalizeOptional(body.OverrideReason, "overrideReason", 512),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = prepared.Lines.Select((line, index) => new SupplierInvoiceLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SupplierInvoiceId = invoiceId,
            LineNo = index + 1,
            ItemId = line.ItemId,
            Description = line.Description,
            Quantity = line.Quantity,
            Uom = line.Uom,
            UnitPrice = line.UnitPrice,
            NetAmount = line.NetAmount,
            TaxCode = line.TaxCode,
            TaxRate = line.TaxRate,
            TaxAmount = line.TaxAmount,
            GrossAmount = line.GrossAmount,
            AccountRole = line.AccountRole,
        }).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.SupplierInvoices.Add(invoice);
        database.SupplierInvoiceLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierInvoiceCreate,
            requestFingerprint,
            invoiceId,
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replayed = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.SupplierInvoiceCreate,
                requestFingerprint,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.SupplierInvoices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

                    return Results.Ok(await ViewAsync(database, existing, true, cancellationToken));
                }
            }

            var identity = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.SupplierId == body.SupplierId
                        && x.SupplierInvoiceNumber == supplierInvoiceNumber,
                    cancellationToken);

            if (identity is not null && identity.GrossAmount == prepared.GrossAmount)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, identity.LegalEntityId, cancellationToken);

                return Results.Ok(await ViewAsync(database, identity, true, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE,
                "Another supplier invoice claimed the same supplier invoice number concurrently.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.supplier_invoice.create",
                "SupplierInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                null,
                new
                {
                    invoice.Number,
                    invoice.SupplierInvoiceNumber,
                    invoice.SupplierId,
                    invoice.Currency,
                    invoice.NetAmount,
                    invoice.TaxAmount,
                    invoice.GrossAmount,
                    invoice.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(invoice.Version);
        return Results.Created(
            $"/api/v1/supplier-invoices/{invoice.Id}",
            await ViewAsync(database, invoice, false, cancellationToken));
    }
}
