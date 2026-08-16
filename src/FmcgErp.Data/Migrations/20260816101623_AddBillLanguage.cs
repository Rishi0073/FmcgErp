using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBillLanguage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProductNameHindi",
                table: "SalesReturnLines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductNameTamil",
                table: "SalesReturnLines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PrintLanguageCode",
                table: "SalesInvoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductNameHindi",
                table: "SalesInvoiceLines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductNameTamil",
                table: "SalesInvoiceLines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductNameHindi",
                table: "HeldBillLines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductNameTamil",
                table: "HeldBillLines",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProductNameHindi",
                table: "SalesReturnLines");

            migrationBuilder.DropColumn(
                name: "ProductNameTamil",
                table: "SalesReturnLines");

            migrationBuilder.DropColumn(
                name: "PrintLanguageCode",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "ProductNameHindi",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "ProductNameTamil",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "ProductNameHindi",
                table: "HeldBillLines");

            migrationBuilder.DropColumn(
                name: "ProductNameTamil",
                table: "HeldBillLines");
        }
    }
}
