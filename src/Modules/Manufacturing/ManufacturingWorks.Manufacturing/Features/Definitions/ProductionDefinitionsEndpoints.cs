using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionDefinitionsEndpoints
{
    internal static string NormalizeProductionModel(string? value)
    {
        var model = value?.Trim().ToLowerInvariant() ?? "";

        return model switch
        {
            ProductionModels.Process => ProductionModels.Process,
            ProductionModels.Discrete => ProductionModels.Discrete,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The production model must be process or discrete.",
                new Dictionary<string, string> { ["productionModel"] = "process or discrete." }),
        };
    }
}
