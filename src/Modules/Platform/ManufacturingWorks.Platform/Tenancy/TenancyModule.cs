using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Platform.Tenancy;

public static class TenancyModule
{
    public static IServiceCollection AddTenancyModule(this IServiceCollection services, IConfiguration configuration) => services;

    public static IEndpointRouteBuilder MapTenancyModule(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/tenants", ProvisionTenant.Handle)
            .Produces<ProvisionTenant.ProvisioningResult>()
            .Produces<ProvisionTenant.ProvisioningResult>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        app.MapGet("/api/v1/tenants", ListTenants.Handle)
            .Produces<PageView<TenantView>>()
            .WithPaging();
        app.MapGet("/api/v1/tenants/{tenantId:guid}", GetTenant.Handle)
            .Produces<TenantView>()
            .WithETag();

        app.MapPost("/api/v1/organizations", CreateOrganization.Handle)
            .Produces<OrganizationView>(StatusCodes.Status201Created);
        app.MapGet("/api/v1/organizations", ListOrganizations.Handle)
            .Produces<PageView<OrganizationView>>()
            .WithPaging();

        app.MapPost("/api/v1/legal-entities", CreateLegalEntity.Handle)
            .Produces<LegalEntityView>(StatusCodes.Status201Created);
        app.MapGet("/api/v1/legal-entities", ListLegalEntities.Handle)
            .Produces<PageView<LegalEntityView>>()
            .WithPaging();
        app.MapGet("/api/v1/legal-entities/{legalEntityId:guid}", GetLegalEntity.Handle)
            .Produces<LegalEntityView>()
            .WithETag();
        app.MapPatch("/api/v1/legal-entities/{legalEntityId:guid}", PatchLegalEntity.Handle)
            .Produces<LegalEntityView>()
            .WithIfMatch()
            .WithETag();
        app.MapPost("/api/v1/legal-entities/{legalEntityId:guid}/deactivate", DeactivateLegalEntity.Handle)
            .Produces<LegalEntityView>()
            .WithIfMatch()
            .WithETag();

        app.MapPost("/api/v1/facilities", CreateFacility.Handle)
            .Produces<FacilityView>(StatusCodes.Status201Created);
        app.MapGet("/api/v1/facilities", ListFacilities.Handle)
            .Produces<PageView<FacilityView>>()
            .WithPaging();
        app.MapGet("/api/v1/facilities/{facilityId:guid}", GetFacility.Handle)
            .Produces<FacilityView>()
            .WithETag();
        app.MapPatch("/api/v1/facilities/{facilityId:guid}", PatchFacility.Handle)
            .Produces<FacilityView>()
            .WithIfMatch()
            .WithETag();
        app.MapPost("/api/v1/facilities/{facilityId:guid}/deactivate", DeactivateFacility.Handle)
            .Produces<FacilityView>()
            .WithIfMatch()
            .WithETag();

        app.MapPost("/api/v1/warehouses", CreateWarehouse.Handle)
            .Produces<WarehouseView>(StatusCodes.Status201Created);
        app.MapGet("/api/v1/warehouses", ListWarehouses.Handle)
            .Produces<PageView<WarehouseView>>()
            .WithPaging();
        app.MapGet("/api/v1/warehouses/{warehouseId:guid}", GetWarehouse.Handle)
            .Produces<WarehouseView>()
            .WithETag();
        app.MapPatch("/api/v1/warehouses/{warehouseId:guid}", PatchWarehouse.Handle)
            .Produces<WarehouseView>()
            .WithIfMatch()
            .WithETag();
        app.MapPost("/api/v1/warehouses/{warehouseId:guid}/deactivate", DeactivateWarehouse.Handle)
            .Produces<WarehouseView>()
            .WithIfMatch()
            .WithETag();

        app.MapPost("/api/v1/warehouses/{warehouseId:guid}/storage-locations", CreateStorageLocation.Handle)
            .Produces<StorageLocationView>(StatusCodes.Status201Created);
        app.MapGet("/api/v1/warehouses/{warehouseId:guid}/storage-locations", ListStorageLocations.Handle)
            .Produces<PageView<StorageLocationView>>()
            .WithPaging();
        app.MapPost("/api/v1/storage-locations/{storageLocationId:guid}/deactivate", DeactivateStorageLocation.Handle)
            .Produces<StorageLocationView>()
            .WithIfMatch()
            .WithETag();
        app.MapPatch("/api/v1/storage-locations/{storageLocationId:guid}", PatchStorageLocation.Handle)
            .Produces<StorageLocationView>()
            .WithIfMatch()
            .WithETag();

        app.MapPost("/api/v1/departments", CreateDepartment.Handle)
            .Produces<DepartmentView>(StatusCodes.Status201Created);
        app.MapGet("/api/v1/departments", ListDepartments.Handle)
            .Produces<PageView<DepartmentView>>()
            .WithPaging();
        app.MapPost("/api/v1/departments/{departmentId:guid}/deactivate", DeactivateDepartment.Handle)
            .Produces<DepartmentView>()
            .WithIfMatch()
            .WithETag();
        app.MapPatch("/api/v1/departments/{departmentId:guid}", PatchDepartment.Handle)
            .Produces<DepartmentView>()
            .WithIfMatch()
            .WithETag();

        return app;
    }
}
