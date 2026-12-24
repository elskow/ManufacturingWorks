using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentProviderLookupKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "provider_account",
                schema: "accounting",
                table: "payment_provider_settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provider_identifier",
                schema: "accounting",
                table: "payment_provider_settings",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_provider_settings_provider_environment_provider_acc~",
                schema: "accounting",
                table: "payment_provider_settings",
                columns: new[] { "provider", "environment", "provider_account" });

            migrationBuilder.CreateIndex(
                name: "ix_payment_provider_settings_provider_environment_provider_ide~",
                schema: "accounting",
                table: "payment_provider_settings",
                columns: new[] { "provider", "environment", "provider_identifier" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_payment_provider_settings_provider_environment_provider_acc~",
                schema: "accounting",
                table: "payment_provider_settings");

            migrationBuilder.DropIndex(
                name: "ix_payment_provider_settings_provider_environment_provider_ide~",
                schema: "accounting",
                table: "payment_provider_settings");

            migrationBuilder.DropColumn(
                name: "provider_account",
                schema: "accounting",
                table: "payment_provider_settings");

            migrationBuilder.DropColumn(
                name: "provider_identifier",
                schema: "accounting",
                table: "payment_provider_settings");
        }
    }
}
