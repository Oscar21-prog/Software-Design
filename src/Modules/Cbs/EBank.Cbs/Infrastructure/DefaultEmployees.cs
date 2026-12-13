using EBank.Cbs.Domain;

namespace EBank.Cbs.Infrastructure;

/// <summary>
/// Default bank employees (F6: "CBS keeps a read-only copy of the Employee list (EmployeeReplica), loaded from the same
/// default data as AML"). The user ids must match the employee users of the CRM default data, so that the password
/// check of POST /internal/crm/users/authenticate works for them (decision D-021).
/// </summary>
public static class DefaultEmployees
{
    public static readonly Guid SupportUserId = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    public static readonly Guid ComplianceUserId = Guid.Parse("e0000000-0000-0000-0000-000000000002");
    public static readonly Guid LoanOfficerUserId = Guid.Parse("e0000000-0000-0000-0000-000000000003");
    public static readonly Guid AccountantUserId = Guid.Parse("e0000000-0000-0000-0000-000000000004");
    public static readonly Guid AdminUserId = Guid.Parse("e0000000-0000-0000-0000-000000000005");

    public static EmployeeReplica[] All =>
    [
        new() { UserId = SupportUserId, FullName = "Support Employee", Role = "SUPPORT" },
        new() { UserId = ComplianceUserId, FullName = "Compliance Officer", Role = "COMPLIANCE" },
        new() { UserId = LoanOfficerUserId, FullName = "Loan Officer", Role = "LOAN_OFFICER" },
        new() { UserId = AccountantUserId, FullName = "Bank Accountant", Role = "ACCOUNTANT" },
        new() { UserId = AdminUserId, FullName = "Bank Administrator", Role = "ADMIN" }
    ];
}
