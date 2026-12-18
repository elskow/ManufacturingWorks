using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformTotpAndSessionPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_failed_attempt_at",
                schema: "platform",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "last_totp_step",
                schema: "platform",
                table: "users",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "totp_confirmed",
                schema: "platform",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "totp_secret",
                schema: "platform",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "access_issued_at",
                schema: "platform",
                table: "sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_activity_at",
                schema: "platform",
                table: "sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE platform.sessions
                SET last_activity_at = issued_at,
                    access_issued_at = GREATEST(issued_at, access_expires_at - INTERVAL '15 minutes');
                """);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "access_issued_at",
                schema: "platform",
                table: "sessions",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "last_activity_at",
                schema: "platform",
                table: "sessions",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_failed_attempt_at",
                schema: "platform",
                table: "users");

            migrationBuilder.DropColumn(
                name: "last_totp_step",
                schema: "platform",
                table: "users");

            migrationBuilder.DropColumn(
                name: "totp_confirmed",
                schema: "platform",
                table: "users");

            migrationBuilder.DropColumn(
                name: "totp_secret",
                schema: "platform",
                table: "users");

            migrationBuilder.DropColumn(
                name: "access_issued_at",
                schema: "platform",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "last_activity_at",
                schema: "platform",
                table: "sessions");
        }
    }
}
