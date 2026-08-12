using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class PersistentHeldBills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HeldBills",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CustomerId = table.Column<int>(type: "INTEGER", nullable: true),
                    CustomerName = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    PriceTier = table.Column<int>(type: "INTEGER", nullable: false),
                    HeldAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HeldBills", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HeldBills_Parties_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Parties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "HeldBillLines",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    HeldBillId = table.Column<long>(type: "INTEGER", nullable: false),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    IsQuickSale = table.Column<bool>(type: "INTEGER", nullable: false),
                    Origin = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductName = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    UomCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    HsnCode = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    GstRate = table.Column<double>(type: "REAL", nullable: false),
                    CessRate = table.Column<double>(type: "REAL", nullable: false),
                    IsPriceInclusiveOfTax = table.Column<bool>(type: "INTEGER", nullable: false),
                    CostPrice = table.Column<double>(type: "REAL", nullable: false),
                    Mrp = table.Column<double>(type: "REAL", nullable: false),
                    IsWeighed = table.Column<bool>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<double>(type: "REAL", nullable: false),
                    UnitPrice = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HeldBillLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HeldBillLines_HeldBills_HeldBillId",
                        column: x => x.HeldBillId,
                        principalTable: "HeldBills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HeldBillLines_HeldBillId",
                table: "HeldBillLines",
                column: "HeldBillId");

            migrationBuilder.CreateIndex(
                name: "IX_HeldBills_CompanyId_HeldAtUtc",
                table: "HeldBills",
                columns: new[] { "CompanyId", "HeldAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_HeldBills_CustomerId",
                table: "HeldBills",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_HeldBills_SessionId",
                table: "HeldBills",
                column: "SessionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HeldBillLines");

            migrationBuilder.DropTable(
                name: "HeldBills");
        }
    }
}
