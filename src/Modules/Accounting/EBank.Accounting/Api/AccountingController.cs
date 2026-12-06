using System.Security.Claims;
using EBank.Accounting.Application;
using EBank.Accounting.Domain;
using EBank.BuildingBlocks.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Accounting.Api;

[ApiController]
[Authorize]
[Route("api/v1/admin")]
public sealed class AccountingController(
    GeneralLedgerService ledgerService,
    EndOfDayPostingService eodService) : ControllerBase
{
    private Guid RequireAccountantEmployeeId()
    {
        var role = User.FindFirst(ClaimTypes.Role)?.Value ?? User.FindFirst("role")?.Value;
        if (!string.Equals(role, "ACCOUNTANT", StringComparison.OrdinalIgnoreCase))
        {
            throw new EBankException("PERMISSION_DENIED", "Employee role ACCOUNTANT is required.", 403);
        }

        var sub = User.FindFirst("sub")?.Value
                  ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst("employeeId")?.Value;

        if (!Guid.TryParse(sub, out var employeeId))
        {
            throw new EBankException("UNAUTHORIZED", "Valid employee token is required.", 401);
        }

        return employeeId;
    }

    [HttpGet("ledger/entries")]
    public async Task<ActionResult<LedgerEntriesPageDto>> GetEntries(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] Guid? ledgerAccountId,
        [FromQuery] int page = 0,
        [FromQuery] int size = 50,
        CancellationToken ct = default)
    {
        RequireAccountantEmployeeId();
        return Ok(await ledgerService.GetEntriesAsync(from, to, ledgerAccountId, page, size, ct));
    }

    [HttpGet("ledger/discrepancies")]
    public async Task<ActionResult<IReadOnlyList<ReconciliationRunDto>>> GetDiscrepancies(CancellationToken ct)
    {
        RequireAccountantEmployeeId();
        return Ok(await ledgerService.GetDiscrepanciesAsync(ct));
    }

    [HttpPost("ledger/postings/{id:guid}/retry")]
    public async Task<ActionResult<FlaggedTransactionDto>> RetryPosting(Guid id, CancellationToken ct)
    {
        var employeeId = RequireAccountantEmployeeId();
        return Ok(await ledgerService.RetryFlaggedPostingAsync(id, employeeId, ct));
    }

    [HttpPost("ledger/discrepancies/{id:guid}/resolve")]
    public async Task<ActionResult<ReconciliationRunDto>> ResolveDiscrepancy(
        Guid id,
        [FromBody] ResolveDiscrepancyRequest request,
        CancellationToken ct)
    {
        var employeeId = RequireAccountantEmployeeId();
        return Ok(await ledgerService.ResolveDiscrepancyAsync(id, request, employeeId, ct));
    }

    [HttpPost("ledger/eod-runs")]
    public async Task<ActionResult<ReconciliationRun>> TriggerEodRun(
        [FromQuery] DateOnly date,
        CancellationToken ct)
    {
        RequireAccountantEmployeeId();
        var run = await eodService.RunEndOfDayAsync(date, ct);
        return Ok(run);
    }

    [HttpGet("reports/{type}")]
    public async Task<ActionResult<FinancialReportDto>> GetReport(
        string type,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken ct)
    {
        RequireAccountantEmployeeId();
        return Ok(await ledgerService.GenerateReportAsync(type, from, to, ct));
    }

    [HttpGet("ledger/accounts")]
    public async Task<ActionResult<IReadOnlyList<LedgerAccountDto>>> GetAccounts(CancellationToken ct)
    {
        RequireAccountantEmployeeId();
        return Ok(await ledgerService.GetAccountsAsync(ct));
    }

    [HttpPost("ledger/accounts")]
    public async Task<ActionResult<LedgerAccountDto>> CreateAccount(
        [FromBody] CreateLedgerAccountRequest request,
        CancellationToken ct)
    {
        var employeeId = RequireAccountantEmployeeId();
        var created = await ledgerService.CreateAccountAsync(request, employeeId, ct);
        return Created($"/api/v1/admin/ledger/accounts/{created.Id}", created);
    }

    [HttpPatch("ledger/accounts/{id:guid}")]
    public async Task<ActionResult<LedgerAccountDto>> UpdateAccount(
        Guid id,
        [FromBody] UpdateLedgerAccountRequest request,
        CancellationToken ct)
    {
        var employeeId = RequireAccountantEmployeeId();
        return Ok(await ledgerService.UpdateAccountAsync(id, request, employeeId, ct));
    }

    [HttpPost("ledger/posting-rules")]
    public async Task<ActionResult<PostingRule>> CreatePostingRule(
        [FromBody] CreatePostingRuleRequest request,
        CancellationToken ct)
    {
        var employeeId = RequireAccountantEmployeeId();
        var rule = await ledgerService.CreatePostingRuleAsync(request, employeeId, ct);
        return Created($"/api/v1/admin/ledger/posting-rules/{rule.Id}", rule);
    }
}
