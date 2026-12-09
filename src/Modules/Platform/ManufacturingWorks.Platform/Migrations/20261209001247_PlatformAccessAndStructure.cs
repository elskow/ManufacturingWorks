using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAccessAndStructure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                schema: "platform",
                table: "warehouses",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deactivated_at",
                schema: "platform",
                table: "warehouses",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                schema: "platform",
                table: "storage_locations",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deactivated_at",
                schema: "platform",
                table: "storage_locations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "platform",
                table: "storage_locations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "user_id",
                schema: "platform",
                table: "role_assignments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                schema: "platform",
                table: "legal_entities",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deactivated_at",
                schema: "platform",
                table: "legal_entities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "address_line1",
                schema: "platform",
                table: "facilities",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "address_line2",
                schema: "platform",
                table: "facilities",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "city",
                schema: "platform",
                table: "facilities",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "country_code",
                schema: "platform",
                table: "facilities",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                schema: "platform",
                table: "facilities",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deactivated_at",
                schema: "platform",
                table: "facilities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "postal_code",
                schema: "platform",
                table: "facilities",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                schema: "platform",
                table: "departments",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deactivated_at",
                schema: "platform",
                table: "departments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "facility_id",
                schema: "platform",
                table: "departments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "platform",
                table: "departments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "invitations",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    role_code = table.Column<string>(type: "text", nullable: false),
                    token_hash = table.Column<string>(type: "text", nullable: false),
                    invited_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invitations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_invitations_tenant_id_email",
                schema: "platform",
                table: "invitations",
                columns: new[] { "tenant_id", "email" });

            migrationBuilder.CreateIndex(
                name: "ix_invitations_token_hash",
                schema: "platform",
                table: "invitations",
                column: "token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "invitations",
                schema: "platform");

            migrationBuilder.DropColumn(
                name: "created_at",
                schema: "platform",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "deactivated_at",
                schema: "platform",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "created_at",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropColumn(
                name: "deactivated_at",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropColumn(
                name: "user_id",
                schema: "platform",
                table: "role_assignments");

            migrationBuilder.DropColumn(
                name: "created_at",
                schema: "platform",
                table: "legal_entities");

            migrationBuilder.DropColumn(
                name: "deactivated_at",
                schema: "platform",
                table: "legal_entities");

            migrationBuilder.DropColumn(
                name: "address_line1",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "address_line2",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "city",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "country_code",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "created_at",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "deactivated_at",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "postal_code",
                schema: "platform",
                table: "facilities");

            migrationBuilder.DropColumn(
                name: "created_at",
                schema: "platform",
                table: "departments");

            migrationBuilder.DropColumn(
                name: "deactivated_at",
                schema: "platform",
                table: "departments");

            migrationBuilder.DropColumn(
                name: "facility_id",
                schema: "platform",
                table: "departments");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "platform",
                table: "departments");
        }
    }
}
