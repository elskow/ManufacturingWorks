using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesPlatform : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_warehouses_tenant_id_id",
                schema: "platform",
                table: "warehouses",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_storage_locations_tenant_id_id",
                schema: "platform",
                table: "storage_locations",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_organizations_tenant_id_id",
                schema: "platform",
                table: "organizations",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_memberships_tenant_id_id",
                schema: "platform",
                table: "memberships",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_legal_entities_tenant_id_id",
                schema: "platform",
                table: "legal_entities",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_invitations_tenant_id_id",
                schema: "platform",
                table: "invitations",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_facilities_tenant_id_id",
                schema: "platform",
                table: "facilities",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_departments_tenant_id_id",
                schema: "platform",
                table: "departments",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_warehouses_tenant_id_id",
                schema: "platform",
                table: "warehouses");

            migrationBuilder.DropIndex(
                name: "ix_storage_locations_tenant_id_id",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropIndex(
                name: "ix_organizations_tenant_id_id",
                schema: "platform",
                table: "organizations");

            migrationBuilder.DropIndex(
                name: "ix_memberships_tenant_id_id",
                schema: "platform",
                table: "memberships");

            migrationBuilder.DropIndex(
                name: "ix_legal_entities_tenant_id_id",
                schema: "platform",
                table: "legal_entities");

            migrationBuilder.DropIndex(
                name: "ix_invitations_tenant_id_id",
                schema: "platform",
                table: "invitations");

            migrationBuilder.DropIndex(
                name: "ix_facilities_tenant_id_id",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropIndex(
                name: "ix_departments_tenant_id_id",
                schema: "platform",
                table: "departments");
        }
    }
}
