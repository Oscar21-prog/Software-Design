using System.Security.Claims;
using System.Globalization;
using System.Text.RegularExpressions;
using EBank.BuildingBlocks.Errors;
using EBank.Loans.Contracts.Enums;
using EBank.Loans.Contracts.Internal;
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

    [HttpGet("{id:guid}")]
    [Authorize]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        var application = await applications.GetApplicationAsync(customerId, id, ct);
        return application is null ? NotFound() : Ok(application);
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

[Route("api/v1/loans")]
[Authorize]
public sealed class LoansController(LoanApplicationService applications) : ControllerBase
{
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetApplication(Guid id, CancellationToken ct)
    {
        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        var application = await applications.GetApplicationAsync(customerId, id, ct);
        return application is null ? NotFound() : Ok(application);
    }

    [HttpPost("offers/{id:guid}/sign")]
    public async Task<IActionResult> Sign(Guid id, [FromBody] SignLoanOfferRequest body, CancellationToken ct)
    {
        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        return Ok(await applications.SignAsync(customerId, id, body.Code, ct));
    }

    [HttpPost("offers/{id:guid}/decline")]
    public async Task<IActionResult> Decline(Guid id, CancellationToken ct)
    {
        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        return Ok(await applications.DeclineAsync(customerId, id, ct));
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        return Ok(await applications.ListLoansAsync(customerId, ct));
    }

    [HttpGet("{id:guid}/schedule")]
    public async Task<IActionResult> Schedule(Guid id, CancellationToken ct)
    {
        var customerId = CurrentLoanCustomer.RequireCustomerId(User);
        return Ok(await applications.GetScheduleAsync(customerId, id, ct));
    }

    [HttpGet("calculator")]
    public async Task<IActionResult> Calculator(
        [FromQuery] decimal amount,
        [FromQuery] int termMonths,
        CancellationToken ct)
    {
        return Ok(await applications.CalculateAsync(amount, termMonths, ct));
    }
}

[Route("api/v1/admin/loans")]
[Authorize(Roles = "LOAN_OFFICER")]
public sealed class LoanAdminController(LoanApplicationService applications) : ControllerBase
{
    [HttpGet("applications")]
    public async Task<IActionResult> Pending([FromQuery] LoanApplicationStatus status, CancellationToken ct)
    {
        if (status != LoanApplicationStatus.PENDING_REVIEW)
            return Ok(Array.Empty<LoanApplicationView>());
        return Ok(await applications.ListPendingAsync(ct));
    }

    [HttpPost("applications/{id:guid}/approve")]
    public async Task<IActionResult> Approve(
        Guid id,
        [FromBody] ApproveLoanRequest body,
        CancellationToken ct) =>
        Ok(await applications.ApproveAsync(id, body.OfferedAmount, body.InterestRate, body.TermMonths, ct));

    [HttpPost("applications/{id:guid}/reject")]
    public async Task<IActionResult> Reject(
        Guid id,
        [FromBody] RejectLoanRequest body,
        CancellationToken ct) =>
        Ok(await applications.RejectAsync(id, body.Reason, ct));
}

[Route("internal/loans")]
[AllowAnonymous]
public sealed class LoansInternalController(ILoansInternalApi loans) : ControllerBase
{
    [HttpPost("credit-card-assessments")]
    public Task<CreditCardAssessmentResponse> Assess(
        [FromBody] CreditCardAssessmentRequest request,
        CancellationToken ct) =>
        loans.AssessCreditCardAsync(request, ct);

    [HttpGet("customers/{customerId:guid}/loans")]
    public Task<IReadOnlyList<CustomerLoanResponse>> CustomerLoans(
        Guid customerId,
        CancellationToken ct) =>
        loans.GetCustomerLoansAsync(customerId, ct);
}

public sealed record SignLoanOfferRequest(string? Code);
public sealed record ApproveLoanRequest(decimal OfferedAmount, decimal InterestRate, int TermMonths);
public sealed record RejectLoanRequest(string? Reason);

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
