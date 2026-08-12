using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FmcgErp.Data.Migrations
{
    /// <inheritdoc />
    public partial class CustomerReceiptsAndVouchers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "CashAmount",
                table: "PartyPayments",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<bool>(
                name: "IsReversed",
                table: "PartyPayments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "OnlineAmount",
                table: "PartyPayments",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "ReceiptNumber",
                table: "PartyPayments",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ReversalReason",
                table: "PartyPayments",
                type: "TEXT",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReversedAtUtc",
                table: "PartyPayments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReversedByUserId",
                table: "PartyPayments",
                type: "INTEGER",
                nullable: true);

            // Receipts taken before the split columns existed carried their whole value in
            // Amount plus a single Mode. Without this, every one of them would read as zero cash
            // and zero bank, and the shop's cash summary would silently lose that history.
            // Mode 2 is Upi; anything else was taken as cash.
            migrationBuilder.Sql(
                "UPDATE PartyPayments SET " +
                "  OnlineAmount = CASE WHEN Mode = 2 THEN Amount ELSE 0 END, " +
                "  CashAmount   = CASE WHEN Mode = 2 THEN 0 ELSE Amount END;");

            migrationBuilder.CreateTable(
                name: "PaymentAllocations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PartyPaymentId = table.Column<long>(type: "INTEGER", nullable: false),
                    SalesInvoiceId = table.Column<long>(type: "INTEGER", nullable: false),
                    Amount = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_PartyPayments_PartyPaymentId",
                        column: x => x.PartyPaymentId,
                        principalTable: "PartyPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Vouchers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    VoucherNumber = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    Amount = table.Column<double>(type: "REAL", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    VoucherDateUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsReversed = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReversedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReversalReason = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    ReversedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Vouchers", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PartyPayments_CompanyId_ReceiptNumber",
                table: "PartyPayments",
                columns: new[] { "CompanyId", "ReceiptNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_PartyPaymentId",
                table: "PaymentAllocations",
                column: "PartyPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_SalesInvoiceId",
                table: "PaymentAllocations",
                column: "SalesInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_Vouchers_CompanyId_Kind_VoucherDateUtc",
                table: "Vouchers",
                columns: new[] { "CompanyId", "Kind", "VoucherDateUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Vouchers_CompanyId_VoucherNumber",
                table: "Vouchers",
                columns: new[] { "CompanyId", "VoucherNumber" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentAllocations");

            migrationBuilder.DropTable(
                name: "Vouchers");

            migrationBuilder.DropIndex(
                name: "IX_PartyPayments_CompanyId_ReceiptNumber",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "CashAmount",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "IsReversed",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "OnlineAmount",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "ReceiptNumber",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "ReversalReason",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "ReversedAtUtc",
                table: "PartyPayments");

            migrationBuilder.DropColumn(
                name: "ReversedByUserId",
                table: "PartyPayments");
        }
    }
}
