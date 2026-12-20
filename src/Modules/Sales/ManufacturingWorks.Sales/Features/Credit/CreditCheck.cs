using ManufacturingWorks.Contracts.Accounting;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class CreditCheck
{
    internal static async Task<CreditExposure> RequireAsync(
        ICreditExposureReader reader,
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            return await reader.Get(tenantId, customerId, legalEntityId, timeout.Token)
                ?? throw Unavailable("Accounting returned no credit exposure.");
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.SALES_CREDIT_CHECK_UNAVAILABLE)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Unavailable(exception.Message);
        }
    }

    private static Rejection Unavailable(string detail) =>
        new(
            RejectionCodes.SALES_CREDIT_CHECK_UNAVAILABLE,
            $"The credit check could not be answered: {detail}",
            new Dictionary<string, string> { ["creditCheck"] = "Unavailable." });
}
