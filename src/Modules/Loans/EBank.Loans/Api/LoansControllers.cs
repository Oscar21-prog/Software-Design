using System.Security.Claims;
using System.Globalization;
using System.Text.RegularExpressions;
using EBank.BuildingBlocks.Errors;
using EBank.Loans.Contracts.Enums;
using EBank.Loans.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Loans.Api;

[Route("api/v1/loans/applications")]
[Authorize]
public sealed class LoanApplicationsController(LoanApplicationService applications) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Submit(
        [FromBody] LoanApplicationRequest? body,
        CancellationToken ct)
    {
        if (body is null)
            throw new EBankException("VALIDATION_ERROR", "The loan application body is required.", 400);
        if (body.Purpose is null)
            throw new EBankException("VALIDATION_ERROR", "A loan purpose is required.", 400);

        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        var application = await applications.SubmitAsync(customerId, new SubmitLoanApplicationRequest(
            ParseMoney(body.Amount, "amount"),
            body.TermMonths,
            ParseMoney(body.Income, "income"),
            body.Purpose.Value,
            body.AccountId), ct);
        return StatusCode(StatusCodes.Status201Created, application);
    }

    private static decimal ParseMoney(string? value, string field)
    {
        if (value is null
            || !Regex.IsMatch(value, @"^\d+\.\d{2}$")
            || !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            throw new EBankException("VALIDATION_ERROR", $"{field} must be a string with two decimal places.", 400);
        return amount;
    }
}

public sealed record LoanApplicationRequest(
    string? Amount,
    int TermMonths,
    string? Income,
    LoanPurpose? Purpose,
    Guid AccountId);

internal static class CurrentLoanCustomer
{
    public static Guid RequireCustomerId(ClaimsPrincipal principal)
    {
        var customerId = principal.FindFirstValue("customer_id");
        return Guid.TryParse(customerId, out var id)
            ? id
            : throw new EBankException("UNAUTHORIZED", "A customer session is required.", 401);
    }
}
