using EBank.Cbs.Application;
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
public sealed class ScaController(ScaService sca) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateChallengeRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("purpose and referenceId are required.");
        var user = CurrentUser.From(User);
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
public sealed class AccountsController(AccountService accounts) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var list = await accounts.ListAsync(user.RequireCustomerId(), ct);
        return Ok(list.Select(AccountDto.From));
    }

    /// <summary>CBS-01: open an account (F1 steps 1-2).</summary>
    [HttpPost]
    public async Task<IActionResult> Open([FromBody] OpenAccountRequest? body, CancellationToken ct)
    {
        if (body is null) throw CbsErrors.Validation("type and currency are required.");
        var user = CurrentUser.From(User);
        var view = await accounts.OpenAsync(user.RequireCustomerId(), body.Type, body.Currency ?? "", ct);
        return StatusCode(StatusCodes.Status201Created, AccountDto.From(view));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var user = CurrentUser.From(User);
        var (account, settings) = await accounts.GetAsync(user.RequireCustomerId(), id, ct);
        return Ok(new AccountDetailsDto(AccountDto.From(account),
            new AccountSettingsDto(Money.Format(settings.DailyLimit), settings.DualSignatureRequired)));
    }
}

[Route("api/v1/payments")]
[Authorize]
[TypeFilter(typeof(SessionActivityFilter))]
public sealed class PaymentsController(PaymentService payments) : ControllerBase
{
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
            Money.Parse(body.Amount), body.Currency ?? "", body.Purpose ?? ""), idempotencyKey ?? "", ct);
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
