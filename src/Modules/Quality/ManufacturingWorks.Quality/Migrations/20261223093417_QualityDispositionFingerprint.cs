using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class QualityDispositionFingerprint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "request_fingerprint",
                schema: "quality",
                table: "dispositions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "reversal_of_disposition_id",
                schema: "quality",
                table: "dispositions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_dispositions_reversal_of",
                schema: "quality",
                table: "dispositions",
                columns: new[] { "tenant_id", "reversal_of_disposition_id" },
                unique: true,
                filter: "reversal_of_disposition_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_dispositions_reversal_of",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.DropColumn(
                name: "request_fingerprint",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.DropColumn(
                name: "reversal_of_disposition_id",
                schema: "quality",
                table: "dispositions");
        }
    }
}
