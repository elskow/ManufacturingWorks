using ManufacturingWorks.Contracts.Accounting;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class CreditCheck
{
    internal static async Task<CreditExposure> RequireAsync(
        IServiceProvider services,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var reader = services.GetService<ICreditExposureReader>()
            ?? throw Unavailable("The Accounting module does not expose a credit exposure reader.");

        try
        {
            return await reader.Get(customerId, legalEntityId, cancellationToken)
                ?? throw Unavailable("Accounting returned no credit exposure.");
        }
        catch (Rejection rejection) when (rejection.Code == "SALES_CREDIT_CHECK_UNAVAILABLE")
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
            "SALES_CREDIT_CHECK_UNAVAILABLE",
            $"The credit check could not be answered: {detail}",
            new Dictionary<string, string> { ["creditCheck"] = "Unavailable." });
}
