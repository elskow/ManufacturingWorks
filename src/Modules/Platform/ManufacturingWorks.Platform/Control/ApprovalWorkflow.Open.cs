using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed partial class ApprovalWorkflow
{
    public Task<ApprovalInstanceSnapshot?> Open(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        CancellationToken cancellationToken) =>
        OpenCore(documentType, legalEntityId, documentId, amount, currency, date, false, cancellationToken);

    public async Task<ApprovalInstanceSnapshot> OpenRequired(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var instance = await OpenCore(
            documentType,
            legalEntityId,
            documentId,
            amount,
            currency,
            date,
            true,
            cancellationToken);

        return instance ?? throw new Rejection(
            RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
            "The approval instance could not be opened.");
    }

    private async Task<ApprovalInstanceSnapshot?> OpenCore(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        bool force,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var normalizedType = NormalizeDocumentType(documentType);
        var roundedAmount = Amounts.RoundMoney(amount);

        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "An approval open requires a legal entity.");
        }

        if (roundedAmount < 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An approval amount cannot be negative.",
                "amount",
                "Non-negative.");
        }

        var chain = await ResolveChainAsync(tenantId, legalEntityId, normalizedType, roundedAmount, date, cancellationToken);

        if (!force && chain is null)
        {
            var decision = await Decide(
                new ApprovalQuery(legalEntityId, normalizedType, roundedAmount, date),
                cancellationToken);

            if (!decision.RequiresApproval)
            {
                return null;
            }
        }

        var normalizedCurrency = (currency ?? "").Trim().ToUpperInvariant();

        if (normalizedCurrency.Length != 3)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "currency must be a three-letter ISO 4217 code.",
                "currency",
                "Three-letter ISO 4217 code.");
        }

        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"{tenantId:N}:approval:{normalizedType}:{documentId:N}";

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var lastNumber = await database.ApprovalInstances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.DocumentType == normalizedType
                && x.DocumentId == documentId)
            .MaxAsync(x => (int?)x.InstanceNumber, cancellationToken) ?? 0;

        var instance = new ApprovalInstance
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            DocumentType = normalizedType,
            DocumentId = documentId,
            Amount = roundedAmount,
            Currency = normalizedCurrency,
            InstanceNumber = lastNumber + 1,
            Status = ApprovalStatuses.Pending,
            CurrentStepOrder = 1,
            TotalSteps = chain?.StepRoles.Count ?? 1,
            RequestedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1
        };

        database.ApprovalInstances.Add(instance);

        if (chain is { } resolved)
        {
            foreach (var (roleCode, index) in resolved.StepRoles.Select((role, position) => (role, position)))
            {
                database.ApprovalSteps.Add(new ApprovalStep
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    LegalEntityId = legalEntityId,
                    InstanceId = instance.Id,
                    StepOrder = index + 1,
                    ApproverRoleCode = roleCode,
                    Status = ApprovalStatuses.Pending,
                    CreatedAt = now,
                    Version = 1
                });
            }
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await SnapshotAsync(instance, cancellationToken);
    }

    public Task<ApprovalInstanceSnapshot> Approve(
        Guid instanceId,
        string? reason,
        CancellationToken cancellationToken,
        int? expectedVersion = null) =>
        DecideAsync(instanceId, ApprovalStatuses.Approved, reason, false, expectedVersion, cancellationToken);

    public Task<ApprovalInstanceSnapshot> Reject(
        Guid instanceId,
        string reason,
        CancellationToken cancellationToken,
        int? expectedVersion = null) =>
        DecideAsync(instanceId, ApprovalStatuses.Rejected, reason, true, expectedVersion, cancellationToken);
}
