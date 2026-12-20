using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Tenancy;

public static class TenancyModule
{
    public static IServiceCollection AddTenancyModule(this IServiceCollection services, IConfiguration configuration) => services;

    public static IEndpointRouteBuilder MapTenancyModule(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/tenants", ProvisionTenant.Handle);
        app.MapGet("/api/v1/tenants", ListTenants.Handle);
        app.MapGet("/api/v1/tenants/{tenantId:guid}", GetTenant.Handle);

        app.MapPost("/api/v1/organizations", CreateOrganization.Handle);
        app.MapGet("/api/v1/organizations", ListOrganizations.Handle);

        app.MapPost("/api/v1/legal-entities", CreateLegalEntity.Handle);
        app.MapGet("/api/v1/legal-entities", ListLegalEntities.Handle);
        app.MapGet("/api/v1/legal-entities/{legalEntityId:guid}", GetLegalEntity.Handle);
        app.MapPatch("/api/v1/legal-entities/{legalEntityId:guid}", PatchLegalEntity.Handle);
        app.MapPost("/api/v1/legal-entities/{legalEntityId:guid}/deactivate", DeactivateLegalEntity.Handle);

        app.MapPost("/api/v1/facilities", CreateFacility.Handle);
        app.MapGet("/api/v1/facilities", ListFacilities.Handle);
        app.MapGet("/api/v1/facilities/{facilityId:guid}", GetFacility.Handle);
        app.MapPatch("/api/v1/facilities/{facilityId:guid}", PatchFacility.Handle);
        app.MapPost("/api/v1/facilities/{facilityId:guid}/deactivate", DeactivateFacility.Handle);

        app.MapPost("/api/v1/warehouses", CreateWarehouse.Handle);
        app.MapGet("/api/v1/warehouses", ListWarehouses.Handle);
        app.MapGet("/api/v1/warehouses/{warehouseId:guid}", GetWarehouse.Handle);
        app.MapPatch("/api/v1/warehouses/{warehouseId:guid}", PatchWarehouse.Handle);
        app.MapPost("/api/v1/warehouses/{warehouseId:guid}/deactivate", DeactivateWarehouse.Handle);

        app.MapPost("/api/v1/warehouses/{warehouseId:guid}/storage-locations", CreateStorageLocation.Handle);
        app.MapGet("/api/v1/warehouses/{warehouseId:guid}/storage-locations", ListStorageLocations.Handle);
        app.MapPost("/api/v1/storage-locations/{storageLocationId:guid}/deactivate", DeactivateStorageLocation.Handle);
        app.MapPatch("/api/v1/storage-locations/{storageLocationId:guid}", PatchStorageLocation.Handle);

        app.MapPost("/api/v1/departments", CreateDepartment.Handle);
        app.MapGet("/api/v1/departments", ListDepartments.Handle);
        app.MapPost("/api/v1/departments/{departmentId:guid}/deactivate", DeactivateDepartment.Handle);
        app.MapPatch("/api/v1/departments/{departmentId:guid}", PatchDepartment.Handle);

        return app;
    }
}
