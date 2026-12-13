using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Cbs.Api;

// Customer endpoints of spec §8.10.1. [ApiController] is not used on purpose: invalid bodies arrive as null
// and are answered with the common error body {"error": {...}} instead of ProblemDetails.

[Route("api/v1/auth")]
[AllowAnonymous]
public sealed class AuthController(AuthService auth) : ControllerBase
{
    /// <summary>CBS-06 step 1: password check (CRM) and one-time code by SMS.</summary>
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest? body, CancellationToken ct)
    {
        var challengeId = await auth.LoginAsync(body?.Email ?? "", body?.Password ?? "", body?.DeviceName ?? "", ct);
        return Ok(new LoginResponse(challengeId));
    }

    /// <summary>CBS-06 step 3: code check, session, access and refresh tokens.</summary>
    [HttpPost("verify")]
    public async Task<IActionResult> Verify([FromBody] VerifyLoginRequest? body, CancellationToken ct)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Code)) throw CbsErrors.Validation("challengeId and code are required.");
        var tokens = await auth.VerifyLoginAsync(body.ChallengeId, body.Code, ct);
        return Ok(new { accessToken = tokens.AccessToken, expiresIn = tokens.ExpiresIn, refreshToken = tokens.RefreshToken });
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest? body, CancellationToken ct)
    {
        var result = await auth.RefreshAsync(body?.RefreshToken ?? "", ct);
        return Ok(new { accessToken = result.AccessToken, expiresIn = result.ExpiresIn });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest? body, CancellationToken ct)
    {
        await auth.LogoutAsync(body?.RefreshToken ?? "", ct);
        return NoContent();
    }
}

[Route("api/v1/sca/challenges")]
[Authorize]
[TypeFilter(typeof(SessionActivityFilter))]
public sealed class ScaController(ScaService sca, PaymentService payments, MandateService mandates) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateChallengeRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("purpose and referenceId are required.");
        var user = CurrentUser.From(User);
        // F3 step 3: "The approver must not be the creator; this is checked before the code is created."
        if (body.Purpose == OtpPurpose.PAYMENT_APPROVAL)
            await payments.EnsureCanApproveAsync(user.UserId, user.RequireCustomerId(), body.ReferenceId, ct);
        if (body.Purpose == OtpPurpose.MANDATE_CHANGE)
            await mandates.EnsureCanChangeAsync(user.UserId, user.RequireCustomerId(), body.ReferenceId, ct);
        var id = await sca.CreateOperationChallengeAsync(user.UserId, body.Purpose, body.ReferenceId, ct);
        return StatusCode(StatusCodes.Status201Created, new ChallengeResponse(id));
    }

    [HttpPost("{id:guid}/verify")]
    public async Task<IActionResult> Verify(Guid id, [FromBody] VerifyChallengeRequest? body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body?.Code)) throw CbsErrors.Validation("code is required.");
        var user = CurrentUser.From(User);
        var token = await sca.VerifyOperationChallengeAsync(user.UserId, id, body.Code, ct);
        return Ok(new ScaTokenResponse(token));
    }
}

[Route("api/v1/accounts")]
[Authorize]
[TypeFilter(typeof(SessionActivityFilter))]
public sealed class AccountsController(
    AccountService accounts, StatementService statements, MandateService mandates) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var list = await accounts.ListAsync(user.UserId, user.RequireCustomerId(), ct);
        return Ok(list.Select(AccountDto.From));
    }

    /// <summary>CBS-01: open an account (F1 steps 1-2). customerId opens an account of a legal entity.</summary>
    [HttpPost]
    public async Task<IActionResult> Open([FromBody] OpenAccountRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("type and currency are required.");
        var user = CurrentUser.From(User);
        var view = await accounts.OpenAsync(user.UserId, user.RequireCustomerId(), body.Type, body.Currency ?? "", body.CustomerId, ct);
        return StatusCode(StatusCodes.Status201Created, AccountDto.From(view));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var (account, settings) = await accounts.GetAsync(user.UserId, user.RequireCustomerId(), id, ct);
        return Ok(new AccountDetailsDto(AccountDto.From(account),
            new AccountSettingsDto(Money.Format(settings.DailyLimit), settings.DualSignatureRequired)));
    }

    /// <summary>CBS-03: history with filters, server-side paging of at most 50 rows.</summary>
    [HttpGet("{id:guid}/transactions")]
    public async Task<IActionResult> Transactions(Guid id,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] TransactionType? type,
        [FromQuery] string? minAmount, [FromQuery] string? maxAmount, [FromQuery] string? q,
        [FromQuery] int page = 1, [FromQuery] int size = 50, CancellationToken ct = default)
    {
        var user = CurrentUser.From(User);
        var result = await statements.GetHistoryAsync(user.UserId, user.RequireCustomerId(), id,
            Filter(from, to, type, minAmount, maxAmount, q), page, size, ct);
        return Ok(new PageDto<TransactionRowDto>(result.Items.Select(TransactionRowDto.From).ToList(),
            result.Page, result.Size, result.Total));
    }

    /// <summary>CBS-03: statement export, CSV or PDF, up to 10,000 rows.</summary>
    [HttpGet("{id:guid}/statement")]
    public async Task<IActionResult> Statement(Guid id,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? format,
        [FromQuery] TransactionType? type, [FromQuery] string? minAmount, [FromQuery] string? maxAmount,
        [FromQuery] string? q, CancellationToken ct = default)
    {
        var user = CurrentUser.From(User);
        var file = await statements.ExportAsync(user.UserId, user.RequireCustomerId(), id,
            Filter(from, to, type, minAmount, maxAmount, q), format, ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>CBS-02: list mandates.</summary>
    [HttpGet("{id:guid}/mandates")]
    public async Task<IActionResult> Mandates(Guid id, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var list = await mandates.ListAsync(user.UserId, user.RequireCustomerId(), id, ct);
        return Ok(list.Select(MandateDto.From));
    }

    /// <summary>CBS-02: replace mandates and the dual-signature setting (SCA, purpose MANDATE_CHANGE).</summary>
    [HttpPut("{id:guid}/mandates")]
    public async Task<IActionResult> ReplaceMandates(Guid id, [FromBody] ReplaceMandatesRequest? body,
        [FromHeader(Name = "X-SCA-Token")] string? scaToken, CancellationToken ct)
    {
        if (body?.Mandates is null) throw CbsErrors.Validation("dualSignatureRequired and mandates are required.");
        var user = CurrentUser.From(User);
        var list = await mandates.ReplaceAsync(user.UserId, user.RequireCustomerId(), id, body.DualSignatureRequired,
            body.Mandates.Select(m => new MandateItem(m.UserId, m.Role, m.Permissions ?? [])).ToList(), scaToken, ct);
        return Ok(list.Select(MandateDto.From));
    }

    private static HistoryFilter Filter(DateTimeOffset? from, DateTimeOffset? to, TransactionType? type,
        string? minAmount, string? maxAmount, string? q) =>
        new(from, to, type,
            string.IsNullOrWhiteSpace(minAmount) ? null : Money.Parse(minAmount),
            string.IsNullOrWhiteSpace(maxAmount) ? null : Money.Parse(maxAmount), q);
}

[Route("api/v1/payments")]
[Authorize]
[TypeFilter(typeof(SessionActivityFilter))]
public sealed class PaymentsController(PaymentService payments) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] PaymentStatus? status, [FromQuery] Guid? accountId,
        [FromQuery] int page = 1, [FromQuery] int size = 50, CancellationToken ct = default)
    {
        var user = CurrentUser.From(User);
        var (items, total) = await payments.ListAsync(user.UserId, user.RequireCustomerId(), status, accountId, page, size, ct);
        var (p, s) = Paging.Normalize(page, size);
        return Ok(new PageDto<PaymentDto>(items.Select(PaymentDto.From).ToList(), p, s, total));
    }

    /// <summary>PAY-04: approve a dual-signature payment (SCA, purpose PAYMENT_APPROVAL).</summary>
    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromHeader(Name = "X-SCA-Token")] string? scaToken, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        return Ok(PaymentDto.From(await payments.ApproveAsync(user.UserId, user.RequireCustomerId(), id, scaToken, ct)));
    }

    /// <summary>PAY-04: reject a dual-signature payment with a reason (F3 alternative 3A).</summary>
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectPaymentRequest? body, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        return Ok(PaymentDto.From(await payments.RejectAsync(user.UserId, user.RequireCustomerId(), id, body?.Reason, ct)));
    }

    /// <summary>PAY-01: create a draft with quote (F2 step 1). Requires the Idempotency-Key header (BR-12).</summary>
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreatePaymentRequest? body,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("The payment body is required.");
        var user = CurrentUser.From(User);
        var view = await payments.CreateDraftAsync(user.UserId, user.RequireCustomerId(), new CreatePaymentCommand(
            body.SourceAccountId, body.Type, body.BeneficiaryName ?? "", body.BeneficiaryIban ?? "", body.BeneficiaryBic,
            Money.Parse(body.Amount), body.Currency ?? "", body.Purpose ?? "", body.SaveBeneficiary), idempotencyKey ?? "", ct);
        return StatusCode(StatusCodes.Status201Created, PaymentDto.From(view));
    }

    /// <summary>PAY-01: confirm (F2 steps 2-6). Above EUR 500 the X-SCA-Token header is required (BR-04).</summary>
    [HttpPost("{id:guid}/submit")]
    public async Task<IActionResult> Submit(Guid id, [FromHeader(Name = "X-SCA-Token")] string? scaToken, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var view = await payments.SubmitAsync(user.UserId, user.RequireCustomerId(), id, scaToken, ct);
        return Ok(PaymentDto.From(view));
    }
}

/// <summary>PAY-05: saved recipients of the signed-in customer.</summary>
[Route("api/v1/beneficiaries")]
[Authorize]
[TypeFilter(typeof(SessionActivityFilter))]
public sealed class BeneficiariesController(BeneficiaryService beneficiaries) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        return Ok((await beneficiaries.ListAsync(user.RequireCustomerId(), q, ct)).Select(BeneficiaryDto.From));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] BeneficiaryRequest? body, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var b = await beneficiaries.CreateAsync(user.RequireCustomerId(), body?.Name, body?.Iban, body?.SwiftBic, ct);
        return StatusCode(StatusCodes.Status201Created, BeneficiaryDto.From(b));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] BeneficiaryRequest? body, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        return Ok(BeneficiaryDto.From(await beneficiaries.UpdateAsync(user.RequireCustomerId(), id, body?.Name, body?.Iban, body?.SwiftBic, ct)));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        await beneficiaries.DeleteAsync(user.RequireCustomerId(), id, ct);
        return NoContent();
    }
}

/// <summary>
/// CBS-05 / W-CBS-10: account administration by employees (SUPPORT, ADMIN). The two PATCH endpoints are the spec's;
/// the two GET endpoints feed the account box and audit log of W-CBS-10 (decision D-022).
/// </summary>
[Route("api/v1/admin/accounts")]
[Authorize]
[TypeFilter(typeof(SessionActivityFilter))]
public sealed class AdminAccountsController(AdminAccountService admin) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> FindByIban([FromQuery] string? iban, CancellationToken ct)
    {
        AdminAccountService.EnsureRole(CurrentUser.From(User).Role);
        return Ok(AdminAccountDto.From(await admin.FindByIbanAsync(iban ?? "", ct)));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        AdminAccountService.EnsureRole(CurrentUser.From(User).Role);
        return Ok(AdminAccountDto.From(await admin.GetAsync(id, ct)));
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> ChangeStatus(Guid id, [FromBody] AdminStatusRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("status and reason are required.");
        var user = CurrentUser.From(User);
        await admin.ChangeStatusAsync(user.UserId, user.Role ?? "", id, body.Status, body.Reason, ct);
        return Ok(AdminAccountDto.From(await admin.GetAsync(id, ct)).Account);
    }

    [HttpPatch("{id:guid}/settings")]
    public async Task<IActionResult> ChangeSettings(Guid id, [FromBody] AdminSettingsRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("dailyLimit and reason are required.");
        var user = CurrentUser.From(User);
        var settings = await admin.ChangeDailyLimitAsync(user.UserId, user.Role ?? "", id, Money.Parse(body.DailyLimit), body.Reason, ct);
        return Ok(new AccountSettingsDto(Money.Format(settings.DailyLimit), settings.DualSignatureRequired));
    }
}

/// <summary>
/// Mock of the SEPA/SWIFT networks sending an incoming payment to the bank (F2 "Incoming payments", PAY-02/03).
/// Like the card network mock of Cards (§9.9.2), it is open so the demo can simulate the network (decision D-019).
/// </summary>
[Route("gateway/v1/incoming")]
[AllowAnonymous]
public sealed class PaymentGatewayMockController(IncomingPaymentService incoming) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Receive([FromBody] IncomingPaymentRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("The message body is required.");
        var result = await incoming.ReceiveAsync(new IncomingPayment(body.Type, body.TargetIban ?? "", Money.Parse(body.Amount),
            body.Currency ?? "", body.SenderName ?? "", body.SenderIban, body.SenderBic, body.Purpose, body.MessageId), ct);
        return Ok(new { result = result.Result, transactionId = result.TransactionId });
    }
}