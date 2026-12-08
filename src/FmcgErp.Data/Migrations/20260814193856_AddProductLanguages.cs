using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductLanguages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NameHindi",
                table: "Products",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameTamil",
                table: "Products",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NameHindi",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "NameTamil",
                table: "Products");
        }
    }
}


