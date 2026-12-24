using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class PaymentProviderAdapters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_payment_provider_settings_tenant_id_legal_entity_id_provider",
                schema: "accounting",
                table: "payment_provider_settings");

            migrationBuilder.RenameColumn(
                name: "server_key_protected",
                schema: "accounting",
                table: "payment_provider_settings",
                newName: "credentials_protected");

            migrationBuilder.AddColumn<int>(
                name: "credential_version",
                schema: "accounting",
                table: "payment_provider_settings",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "callback_secret_protected",
                schema: "accounting",
                table: "payment_instructions",
                type: "character varying(4096)",
                maxLength: 4096,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "credential_version",
                schema: "accounting",
                table: "payment_instructions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_payment_provider_settings_tenant_id_legal_entity_id_provide~",
                schema: "accounting",
                table: "payment_provider_settings",
                columns: new[] { "tenant_id", "legal_entity_id", "provider", "environment" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_payment_provider_settings_tenant_id_legal_entity_id_provide~",
                schema: "accounting",
                table: "payment_provider_settings");

            migrationBuilder.DropColumn(
                name: "credential_version",
                schema: "accounting",
                table: "payment_provider_settings");

            migrationBuilder.DropColumn(
                name: "callback_secret_protected",
                schema: "accounting",
                table: "payment_instructions");

            migrationBuilder.DropColumn(
                name: "credential_version",
                schema: "accounting",
                table: "payment_instructions");

            migrationBuilder.RenameColumn(
                name: "credentials_protected",
                schema: "accounting",
                table: "payment_provider_settings",
                newName: "server_key_protected");

            migrationBuilder.CreateIndex(
                name: "ix_payment_provider_settings_tenant_id_legal_entity_id_provider",
                schema: "accounting",
                table: "payment_provider_settings",
                columns: new[] { "tenant_id", "legal_entity_id", "provider" },
                unique: true);
        }
    }
}
