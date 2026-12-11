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
    public static EBankException ApplicationNotFound() =>
        new("CARD_NOT_FOUND", "The loan application or loan was not found.", 404);
    public static EBankException InvalidState() =>
        new("INVALID_STATE", "The loan offer cannot be changed in its current state.", 409);
    public static EBankException CommentRequired() =>
        new("COMMENT_REQUIRED", "A rejection reason is required.", 422);
    public static EBankException ScaCodeInvalid() =>
        new("SCA_CODE_INVALID", "A valid one-time code is required.", 401);
}
