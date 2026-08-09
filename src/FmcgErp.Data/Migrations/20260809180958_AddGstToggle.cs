using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGstToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsGstEnabled",
                table: "Companies",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsGstEnabled",
                table: "Companies");
        }
    }
}
