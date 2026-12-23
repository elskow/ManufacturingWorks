FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props global.json ManufacturingWorks.slnx ./
COPY src/Contracts/ManufacturingWorks.Contracts/ManufacturingWorks.Contracts.csproj src/Contracts/ManufacturingWorks.Contracts/
COPY src/BuildingBlocks/ManufacturingWorks.SharedKernel/ManufacturingWorks.SharedKernel.csproj src/BuildingBlocks/ManufacturingWorks.SharedKernel/
COPY src/Modules/Platform/ManufacturingWorks.Platform/ManufacturingWorks.Platform.csproj src/Modules/Platform/ManufacturingWorks.Platform/
COPY src/Modules/MasterData/ManufacturingWorks.MasterData/ManufacturingWorks.MasterData.csproj src/Modules/MasterData/ManufacturingWorks.MasterData/
COPY src/Modules/Inventory/ManufacturingWorks.Inventory/ManufacturingWorks.Inventory.csproj src/Modules/Inventory/ManufacturingWorks.Inventory/
COPY src/Modules/Procurement/ManufacturingWorks.Procurement/ManufacturingWorks.Procurement.csproj src/Modules/Procurement/ManufacturingWorks.Procurement/
COPY src/Modules/Manufacturing/ManufacturingWorks.Manufacturing/ManufacturingWorks.Manufacturing.csproj src/Modules/Manufacturing/ManufacturingWorks.Manufacturing/
COPY src/Modules/Accounting/ManufacturingWorks.Accounting/ManufacturingWorks.Accounting.csproj src/Modules/Accounting/ManufacturingWorks.Accounting/
COPY src/Modules/Sales/ManufacturingWorks.Sales/ManufacturingWorks.Sales.csproj src/Modules/Sales/ManufacturingWorks.Sales/
COPY src/Modules/Quality/ManufacturingWorks.Quality/ManufacturingWorks.Quality.csproj src/Modules/Quality/ManufacturingWorks.Quality/
COPY src/Modules/Reporting/ManufacturingWorks.Reporting/ManufacturingWorks.Reporting.csproj src/Modules/Reporting/ManufacturingWorks.Reporting/
COPY src/Host/ManufacturingWorks.Api/ManufacturingWorks.Api.csproj src/Host/ManufacturingWorks.Api/

RUN dotnet restore src/Host/ManufacturingWorks.Api/ManufacturingWorks.Api.csproj

COPY src/ src/
RUN dotnet publish src/Host/ManufacturingWorks.Api/ManufacturingWorks.Api.csproj --configuration Release --no-restore --output /app \
    && cp src/Host/ManufacturingWorks.Api/obj/openapi/openapi.json /app/openapi.json

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app ./

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

HEALTHCHECK --interval=10s --timeout=3s --start-period=30s --retries=3 \
    CMD curl -fsS http://localhost:8080/health/live || exit 1

ENTRYPOINT ["dotnet", "ManufacturingWorks.Api.dll"]
