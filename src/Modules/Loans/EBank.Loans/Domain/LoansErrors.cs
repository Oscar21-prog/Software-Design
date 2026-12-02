using EBank.BuildingBlocks.Errors;

namespace EBank.Loans.Domain;

internal static class LoansErrors
{
    public static EBankException Validation(string message) => new("VALIDATION_ERROR", message, 400);
    public static EBankException Unauthorized() => new("UNAUTHORIZED", "A customer session is required.", 401);
    public static EBankException CustomerNotEligible() =>
        new("CUSTOMER_NOT_ELIGIBLE", "An active customer with approved KYC is required to apply for a loan.", 403);
    public static EBankException AccountNotFound() => new("ACCOUNT_NOT_FOUND", "The account was not found.", 404);
    public static EBankException AccountNotOpen() =>
        new("ACCOUNT_NOT_OPEN", "The payout account must belong to you and be open in EUR.", 409);
}
