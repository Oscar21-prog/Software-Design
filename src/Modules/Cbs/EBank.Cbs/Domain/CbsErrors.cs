using EBank.BuildingBlocks.Errors;

namespace EBank.Cbs.Domain;

/// <summary>Error codes of spec §8.10.4, with their HTTP status.</summary>
public static class CbsErrors
{
    public static EBankException Validation(string message) => new("VALIDATION_ERROR", message, 400);
    public static EBankException InvalidIban() => new("INVALID_IBAN", "The IBAN is not valid.", 400);

    public static EBankException SignInFailed() => new("INVALID_CREDENTIALS", "Sign-in failed.", 401);
    public static EBankException ScaRequired() => new("SCA_REQUIRED", "Strong customer authentication is required.", 401);
    public static EBankException ScaCodeInvalid(string message = "The code is wrong or has expired.") => new("SCA_CODE_INVALID", message, 401);
    public static EBankException SessionExpired() => new("SESSION_EXPIRED", "Your session has ended. Please sign in again.", 401);

    public static EBankException PermissionDenied() => new("PERMISSION_DENIED", "You do not have permission for this action.", 403);
    public static EBankException CustomerRestricted() => new("CUSTOMER_RESTRICTED", "Your profile is restricted. Contact support.", 403);
    public static EBankException CustomerNotActive() => new("CUSTOMER_NOT_ACTIVE", "Your profile is not active yet.", 403);

    public static EBankException AccountNotFound(string message = "Account not found.") => new("ACCOUNT_NOT_FOUND", message, 404);

    public static EBankException AccountNotOpen() => new("ACCOUNT_NOT_OPEN", "The account is closed or frozen for this operation.", 409);
    public static EBankException InvalidState(string message) => new("INVALID_STATE", message, 409);
    public static EBankException VersionConflict() => new("VERSION_CONFLICT", "The data was changed by another request. Try again.", 409);

    public static EBankException SameUserApproval() => new("SAME_USER_APPROVAL", "A payment cannot be approved by the user who created it.", 403);
    public static EBankException LastAdmin(string message) => new("LAST_ADMIN", message, 409);
    public static EBankException AccountNotEmpty() => new("ACCOUNT_NOT_EMPTY", "Account cannot be closed: balance must be zero and no active holds.", 409);
    public static EBankException MandateUserInvalid() => new("MANDATE_USER_INVALID", "Assigned user must have an active and verified KYC status.", 422);
    public static EBankException GatewayUnavailable() => new("GATEWAY_UNAVAILABLE", "The payment network did not answer.", 502);

    public static EBankException InsufficientFunds() => new("INSUFFICIENT_FUNDS", "Insufficient available balance or daily limit exceeded.", 422);
    public static EBankException DailyLimitExceeded() => new("DAILY_LIMIT_EXCEEDED", "Insufficient available balance or daily limit exceeded.", 422);
}
