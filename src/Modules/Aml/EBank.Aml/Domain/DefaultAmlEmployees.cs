namespace EBank.Aml.Domain;

/// <summary>
/// Default bank employees owned by AML (spec §11.7.2, decision D-021).
/// User IDs match CBS DefaultEmployees and CRM employee users.
/// </summary>
public static class DefaultAmlEmployees
{
    public static readonly Guid SupportUserId = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    public static readonly Guid ComplianceUserId = Guid.Parse("e0000000-0000-0000-0000-000000000002");
    public static readonly Guid LoanOfficerUserId = Guid.Parse("e0000000-0000-0000-0000-000000000003");
    public static readonly Guid AccountantUserId = Guid.Parse("e0000000-0000-0000-0000-000000000004");
    public static readonly Guid AdminUserId = Guid.Parse("e0000000-0000-0000-0000-000000000005");

    public static Employee[] All =>
    [
        new() { Id = SupportUserId, UserId = SupportUserId, Role = EmployeeRole.SUPPORT },
        new() { Id = ComplianceUserId, UserId = ComplianceUserId, Role = EmployeeRole.COMPLIANCE },
        new() { Id = LoanOfficerUserId, UserId = LoanOfficerUserId, Role = EmployeeRole.LOAN_OFFICER },
        new() { Id = AccountantUserId, UserId = AccountantUserId, Role = EmployeeRole.ACCOUNTANT },
        new() { Id = AdminUserId, UserId = AdminUserId, Role = EmployeeRole.ADMIN }
    ];

    public static string GetDisplayName(Guid employeeId)
    {
        if (employeeId == SupportUserId) return "Support Employee";
        if (employeeId == ComplianceUserId) return "Compliance Officer";
        if (employeeId == LoanOfficerUserId) return "Loan Officer";
        if (employeeId == AccountantUserId) return "Bank Accountant";
        if (employeeId == AdminUserId) return "Bank Administrator";
        return $"Officer {employeeId.ToString("N")[..8]}";
    }
}
