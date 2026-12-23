using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierPaymentsEndpoints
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
        SupplierPaymentCreateRequest body,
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
            SubledgerOperations.SupplierPaymentCreate,
            requestFingerprint,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier payment matches the idempotency key.");

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);
        Format.EnsureIdentifier(body.SupplierId, "supplierId");
        Subledger.EnsureDate(body.PaymentDate, "paymentDate");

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

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var amount = AccountingFormat.ParseAmount(body.Amount, "amount");
        Subledger.EnsureAmountCurrency(body.Amount, currency, "amount");

        if (amount <= 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "A supplier payment requires a positive amount.");
        }

        var allocations = ParseAllocations(body.Allocations, amount, currency);
        await ValidateInvoicesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.SupplierId,
            currency,
            allocations,
            cancellationToken);

        var withholding = await ResolveWithholdingAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.WithholdingTaxCode,
            Amounts.RoundMoney(allocations.Sum(x => x.Amount)),
            amount,
            cancellationToken);

        var paymentId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(database, numbering, "payment", body.LegalEntityId, cancellationToken);

        var payment = new SupplierPayment
        {
            Id = paymentId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Number = number,
            BankAccountCode = bankAccountCode,
            PaymentDate = body.PaymentDate,
            Currency = currency,
            Amount = amount,
            WithholdingTaxCode = withholding.Code,
            WithholdingTaxBase = withholding.Base,
            WithholdingTaxAmount = withholding.Amount,
            WithholdingAccountId = withholding.AccountId,
            Status = SubledgerStatuses.Draft,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var rows = allocations.Select(allocation => new SupplierPaymentAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SupplierPaymentId = paymentId,
            SupplierInvoiceId = allocation.InvoiceId,
            Amount = allocation.Amount,
        }).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.SupplierPayments.Add(payment);
        database.SupplierPaymentAllocations.AddRange(rows);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierPaymentCreate,
            requestFingerprint,
            paymentId,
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
                SubledgerOperations.SupplierPaymentCreate,
                requestFingerprint,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.SupplierPayments
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The supplier payment was created concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.supplier_payment.create",
                "SupplierPayment",
                payment.Id,
                payment.LegalEntityId,
                null,
                new
                {
                    payment.Number,
                    payment.SupplierId,
                    payment.BankAccountCode,
                    payment.PaymentDate,
                    payment.Currency,
                    payment.Amount,
                    payment.WithholdingTaxCode,
                    payment.WithholdingTaxBase,
                    payment.WithholdingTaxAmount,
                    payment.WithholdingAccountId,
                    payment.NetCashAmount,
                    allocationCount = rows.Count,
                    payment.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(payment.Version);
        return Results.Created(
            $"/api/v1/supplier-payments/{payment.Id}",
            await ViewAsync(database, payment, cancellationToken));
    }

}
