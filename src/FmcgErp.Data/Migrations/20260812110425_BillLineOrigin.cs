using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class BillLineOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Origin",
                table: "SalesInvoiceLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Lines already on file predate the column. Catalogue lines are correct at the
            // default (0 = Catalog); a scanned one is indistinguishable from a searched one
            // after the fact, so they stay Catalog rather than being guessed at. Existing
            // uncatalogued lines split by whether the cashier gave them a name: 3 = DirectSale,
            // 2 = QuickSale.
            migrationBuilder.Sql(
                "UPDATE SalesInvoiceLines SET Origin = " +
                "  CASE WHEN TRIM(COALESCE(ProductName, '')) = '' THEN 2 ELSE 3 END " +
                "WHERE IsQuickSale = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Origin",
                table: "SalesInvoiceLines");
        }
    }
}
