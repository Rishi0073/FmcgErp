using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class InternalSearchNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "InternalNumber",
                table: "Products",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Products_CompanyId_InternalNumber",
                table: "Products",
                columns: new[] { "CompanyId", "InternalNumber" },
                unique: true,
                filter: "\"InternalNumber\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_CompanyId_InternalNumber",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "InternalNumber",
                table: "Products");
        }
    }
}
