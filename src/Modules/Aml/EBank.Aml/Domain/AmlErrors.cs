using EBank.BuildingBlocks.Errors;

namespace EBank.Aml.Domain;

// Error codes from spec §11.8.

public static class AmlErrors
{
    public static EBankException Validation(string message) => new("VALIDATION_ERROR", message, 400);
    public static EBankException PermissionDenied() => new("PERMISSION_DENIED", "COMPLIANCE role is required.", 403);
    public static EBankException NotFound(string message) => new("NOT_FOUND", message, 404);
    public static EBankException AlertAlreadyTaken() => new("ALERT_ALREADY_TAKEN", "This alert has already been taken.", 409);
    public static EBankException CaseClosed() => new("CASE_CLOSED", "This case has already been closed.", 409);
    public static EBankException VersionConflict() => new("VERSION_CONFLICT", "Concurrent modification detected.", 409);
    public static EBankException CommentRequired() => new("COMMENT_REQUIRED", "A comment is required before a decision.", 422);
    public static EBankException FiuUnavailable() => new("FIU_UNAVAILABLE", "FNTT is unavailable. The report was not sent. Please try again.", 502);
}
