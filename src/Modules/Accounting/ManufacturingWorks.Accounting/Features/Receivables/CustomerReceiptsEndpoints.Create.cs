using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerReceiptsEndpoints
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
        CustomerReceiptCreateRequest body,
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
            SubledgerOperations.CustomerReceiptCreate,
            requestFingerprint,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.CustomerReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer receipt matches the idempotency key.");

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);
        Format.EnsureIdentifier(body.CustomerId, "customerId");
        Subledger.EnsureDate(body.ValueDate, "valueDate");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");

        var partner = await partners.Get(tenantId, body.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner is not a customer.");
        }

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var amount = AccountingFormat.ParseAmount(body.Amount, "amount");
        Subledger.EnsureAmountCurrency(body.Amount, currency, "amount");

        if (amount <= 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "A customer receipt requires a positive amount.");
        }

        var allocations = ParseAllocations(body.Allocations, amount, currency);
        await ValidateInvoicesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.CustomerId,
            currency,
            allocations,
            cancellationToken);

        var allocated = Amounts.RoundMoney(allocations.Sum(x => x.Amount));
        var unapplied = Amounts.RoundMoney(amount - allocated);

        var receiptId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(database, numbering, "receipt", body.LegalEntityId, cancellationToken);

        var receipt = new CustomerReceipt
        {
            Id = receiptId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Number = number,
            BankAccountCode = bankAccountCode,
            ValueDate = body.ValueDate,
            Currency = currency,
            Amount = amount,
            UnappliedAmount = unapplied,
            Status = SubledgerStatuses.Draft,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var rows = allocations.Select(allocation => new CustomerReceiptAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CustomerReceiptId = receiptId,
            CustomerInvoiceId = allocation.InvoiceId,
            Amount = allocation.Amount,
        }).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.CustomerReceipts.Add(receipt);
        database.CustomerReceiptAllocations.AddRange(rows);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerReceiptCreate,
            requestFingerprint,
            receiptId,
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
                SubledgerOperations.CustomerReceiptCreate,
                requestFingerprint,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.CustomerReceipts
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
                "The customer receipt was created concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.customer_receipt.create",
                "CustomerReceipt",
                receipt.Id,
                receipt.LegalEntityId,
                null,
                new
                {
                    receipt.Number,
                    receipt.CustomerId,
                    receipt.BankAccountCode,
                    receipt.ValueDate,
                    receipt.Currency,
                    receipt.Amount,
                    receipt.UnappliedAmount,
                    allocationCount = rows.Count,
                    receipt.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(receipt.Version);
        return Results.Created(
            $"/api/v1/customer-receipts/{receipt.Id}",
            await ViewAsync(database, receipt, cancellationToken));
    }

}
