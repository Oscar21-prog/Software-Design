using System.Text.RegularExpressions;
using EBank.BuildingBlocks.Errors;
using EBank.Crm.Domain;
using Microsoft.AspNetCore.Identity;

namespace EBank.Crm.Application;

public sealed class PasswordService
{
    private readonly PasswordHasher<User> _hasher = new();

    public void ValidatePolicy(string password)
    {
        if (string.IsNullOrWhiteSpace(password) ||
            password.Length < 8 ||
            !Regex.IsMatch(password, "[A-Z]") ||
            !Regex.IsMatch(password, "[a-z]") ||
            !Regex.IsMatch(password, "[0-9]") ||
            !Regex.IsMatch(password, "[^a-zA-Z0-9]"))
        {
            throw new EBankException(
                "WEAK_PASSWORD",
                "Password must be at least 8 characters long and contain at least one uppercase letter, one lowercase letter, one digit, and one special character.",
                400);
        }
    }

    public string HashPassword(User user, string password) =>
        _hasher.HashPassword(user, password);

    public bool VerifyPassword(User user, string password)
    {
        var result = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        return result != PasswordVerificationResult.Failed;
    }
}

