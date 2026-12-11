using EBank.BuildingBlocks.Errors;

namespace EBank.Cards.Domain;

internal static class CardsErrors
{
    public static EBankException Validation(string message) => new("VALIDATION_ERROR", message, 400);
    public static EBankException Unauthorized() => new("UNAUTHORIZED", "A customer session is required.", 401);
    public static EBankException CustomerNotEligible() =>
        new("CUSTOMER_NOT_ELIGIBLE", "Only an active customer can order a debit card.", 403);
    public static EBankException AccountNotFound() => new("ACCOUNT_NOT_FOUND", "The account was not found.", 404);
    public static EBankException AccountNotOpen() =>
        new("ACCOUNT_NOT_OPEN", "The account must belong to you and be open in EUR.", 409);
    public static EBankException CardNotFound() => new("CARD_NOT_FOUND", "The card was not found.", 404);
    public static EBankException InvalidState() => new("INVALID_STATE", "The card cannot be activated in its current state.", 409);
    public static EBankException ScaCodeInvalid() =>
        new("SCA_CODE_INVALID", "A valid card-activation SCA token is required.", 401);
    public static EBankException CardLimitMissing() =>
        new("INTERNAL_ERROR", "The card is missing its spending-limit record.", 500);
    public static EBankException CreditLimitOutOfRange() =>
        new("CREDIT_LIMIT_OUT_OF_RANGE", "The requested credit limit must be between 100.00 and 10000.00 EUR.", 422);
    public static EBankException AmountAboveOutstanding() =>
        new("AMOUNT_ABOVE_OUTSTANDING", "The repayment amount cannot exceed the outstanding balance.", 422);
    public static EBankException ServiceUnavailable() =>
        new("SERVICE_UNAVAILABLE", "The credit assessment service is unavailable.", 503);
}
