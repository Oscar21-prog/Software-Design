using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

#nullable disable

namespace EBank.Loans.Infrastructure.Migrations
{
    [DbContext(typeof(LoansDbContext))]
    [Migration("20261211155506_PabloLoansDec13Features")]
    public partial class PabloLoansDec13Features : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(name: "CreditScore", schema: "loans", table: "LoanApplications", type: "integer", nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "NewPaymentEstimate", schema: "loans", table: "LoanApplications", type: "numeric(18,2)", precision: 18, scale: 2, nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "ExistingMonthlyPayments", schema: "loans", table: "LoanApplications", type: "numeric(18,2)", precision: 18, scale: 2, nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "PaymentToIncomeRatio", schema: "loans", table: "LoanApplications", type: "numeric(18,6)", precision: 18, scale: 6, nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "OfferId", schema: "loans", table: "LoanApplications", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "OfferedAmount", schema: "loans", table: "LoanApplications", type: "numeric(18,2)", precision: 18, scale: 2, nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "InterestRate", schema: "loans", table: "LoanApplications", type: "numeric(18,2)", precision: 18, scale: 2, nullable: true);
            migrationBuilder.AddColumn<int>(name: "OfferedTermMonths", schema: "loans", table: "LoanApplications", type: "integer", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "LoanId", schema: "loans", table: "LoanApplications", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<string>(name: "LoanStatus", schema: "loans", table: "LoanApplications", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateTimeOffset>(name: "DisbursedAt", schema: "loans", table: "LoanApplications", type: "timestamp with time zone", nullable: true);

            migrationBuilder.CreateTable(
                name: "Loans",
                schema: "loans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PrincipalAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    RemainingPrincipal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    InterestRate = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TermMonths = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_Loans", x => x.Id));

            migrationBuilder.CreateTable(
                name: "LoanInstallments",
                schema: "loans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LoanId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallmentNumber = table.Column<int>(type: "integer", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    PrincipalAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    InterestAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Paid = table.Column<bool>(type: "boolean", nullable: false),
                    Missed = table.Column<bool>(type: "boolean", nullable: false),
                    PaidAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_LoanInstallments", x => x.Id));

            migrationBuilder.CreateIndex(name: "IX_LoanInstallments_LoanId", schema: "loans", table: "LoanInstallments", column: "LoanId");
            migrationBuilder.CreateIndex(name: "IX_Loans_CustomerId", schema: "loans", table: "Loans", column: "CustomerId");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "LoanInstallments", schema: "loans");
            migrationBuilder.DropTable(name: "Loans", schema: "loans");
            migrationBuilder.DropColumn(name: "CreditScore", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "NewPaymentEstimate", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "ExistingMonthlyPayments", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "PaymentToIncomeRatio", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "OfferId", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "OfferedAmount", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "InterestRate", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "OfferedTermMonths", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "LoanId", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "LoanStatus", schema: "loans", table: "LoanApplications");
            migrationBuilder.DropColumn(name: "DisbursedAt", schema: "loans", table: "LoanApplications");
        }
    }
}
