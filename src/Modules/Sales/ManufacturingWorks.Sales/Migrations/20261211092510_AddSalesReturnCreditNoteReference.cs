using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesReturnCreditNoteReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "accounting_reference",
                schema: "sales",
                table: "sales_returns",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "credit_note_id",
                schema: "sales",
                table: "sales_returns",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "accounting_reference",
                schema: "sales",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "credit_note_id",
                schema: "sales",
                table: "sales_returns");
        }
    }
}
