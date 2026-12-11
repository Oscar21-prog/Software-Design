using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

#nullable disable

namespace EBank.Cards.Infrastructure.Migrations
{
    [DbContext(typeof(CardsDbContext))]
    [Migration("20261211155506_PabloCardsDec13Features")]
    public partial class PabloCardsDec13Features : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "CardId",
                schema: "cards",
                table: "CardOrders",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");
            migrationBuilder.AddColumn<Guid>(
                name: "ReplacesCardId",
                schema: "cards",
                table: "Cards",
                type: "uuid",
                nullable: true);
            migrationBuilder.AddColumn<decimal>(
                name: "CreditLimit",
                schema: "cards",
                table: "Cards",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
            migrationBuilder.AddColumn<decimal>(
                name: "OutstandingAmount",
                schema: "cards",
                table: "Cards",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
            migrationBuilder.AddColumn<decimal>(
                name: "PendingAmount",
                schema: "cards",
                table: "Cards",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "CardAuthorizations",
                schema: "cards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NetworkRequestId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CardId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    FinalAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    MerchantName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    MerchantCountry = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    DeclineReason = table.Column<string>(type: "text", nullable: true),
                    HoldId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_CardAuthorizations", x => x.Id));

            migrationBuilder.CreateTable(
                name: "CardRepayments",
                schema: "cards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CardId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_CardRepayments", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_CardAuthorizations_NetworkRequestId",
                schema: "cards",
                table: "CardAuthorizations",
                column: "NetworkRequestId",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_CardRepayments_CardId_Id",
                schema: "cards",
                table: "CardRepayments",
                columns: new[] { "CardId", "Id" });
            migrationBuilder.CreateIndex(
                name: "IX_CardRepayments_CustomerId_IdempotencyKey",
                schema: "cards",
                table: "CardRepayments",
                columns: new[] { "CustomerId", "IdempotencyKey" },
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CardAuthorizations", schema: "cards");
            migrationBuilder.DropTable(name: "CardRepayments", schema: "cards");
            migrationBuilder.DropColumn(name: "ReplacesCardId", schema: "cards", table: "Cards");
            migrationBuilder.DropColumn(name: "CreditLimit", schema: "cards", table: "Cards");
            migrationBuilder.DropColumn(name: "OutstandingAmount", schema: "cards", table: "Cards");
            migrationBuilder.DropColumn(name: "PendingAmount", schema: "cards", table: "Cards");
        }
    }
}
