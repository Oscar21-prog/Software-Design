namespace EBank.Aml.Domain;

// Enums defined in spec §11.7.3 and §11.7.4.

public enum EmployeeRole
{
    SUPPORT,
    OPERATIONS,
    COMPLIANCE,
    AUDITOR,
    LOAN_OFFICER,
    ACCOUNTANT,
    ADMIN
}

public enum RuleType
{
    AMOUNT_THRESHOLD,
    VELOCITY,
    HIGH_RISK_COUNTRY
}

public enum RuleAction
{
    ALERT,
    HOLD
}

public enum AlertStatus
{
    NEW,
    IN_CASE,
    CLOSED
}

public enum AlertReason
{
    RULE_MATCH,
    SCREENING_FAILED
}

public enum CaseStatus
{
    IN_REVIEW,
    CLOSED_FALSE_POSITIVE,
    CLOSED_REPORTED
}

public enum RiskLevel
{
    LOW,
    MEDIUM,
    HIGH
}

public enum TransactionDirection
{
    INCOMING,
    OUTGOING
}

public enum AmlTransactionStatus
{
    PENDING,
    ON_HOLD,
    COMPLETED,
    REJECTED,
    DECLINED
}

public enum AmlCustomerType
{
    INDIVIDUAL,
    LEGAL_ENTITY
}

public enum AmlKycStatus
{
    APPROVED,
    REJECTED
}
