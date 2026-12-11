using System.Security.Claims;
using EBank.Cards.Contracts.Enums;
using EBank.Cards.Contracts.Internal;
using EBank.BuildingBlocks.Errors;
using EBank.Cards.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Cards.Api;

[Route("api/v1/cards")]
[Authorize]
public sealed class CardsController(CardService cards) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.ListCardsAsync(customerId, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.GetCardAsync(customerId, id, ct));
    }

    [HttpPost("orders")]
    public async Task<IActionResult> Order(
        [FromBody] OrderCardRequest? body,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct)
    {
        if (body is null)
            throw new EBankException("VALIDATION_ERROR", "The card order body is required.", 400);
        var customerId = CurrentCustomer.RequireCustomerId(User);
        if (body.Type == CardType.CREDIT)
        {
            if (body.RequestedCreditLimit is null && body.ReplacesCardId is null)
                throw new EBankException("VALIDATION_ERROR", "A requested credit limit is required.", 400);
            var creditOrder = await cards.OrderCreditCardAsync(
                customerId,
                idempotencyKey,
                body.RequestedCreditLimit ?? 0m,
                body.ReplacesCardId,
                ct);
            return StatusCode(201, creditOrder);
        }
        if (body.Type != CardType.DEBIT || body.AccountId is null)
            throw new EBankException("VALIDATION_ERROR", "A debit card accountId is required.", 400);
        var order = await cards.OrderDebitCardAsync(customerId, idempotencyKey, body.AccountId.Value, body.ReplacesCardId, ct);
        return CreatedAtAction(nameof(Get), new { id = order.CardId }, order);
    }

    [HttpPost("{id:guid}/activate")]
    public async Task<IActionResult> Activate(
        Guid id,
        [FromHeader(Name = "X-SCA-Token")] string? scaToken,
        CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.ActivateAsync(customerId, id, scaToken, ct));
    }

    [HttpPut("{id:guid}/limits")]
    public async Task<IActionResult> UpdateLimits(Guid id, [FromBody] UpdateCardLimitsRequest body, CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.UpdateLimitsAsync(customerId, id,
            body.PerTransactionAmount ?? 0m, body.DailyAmount ?? 0m, ct));
    }

    [HttpPost("{id:guid}/block")]
    public async Task<IActionResult> Block(Guid id, CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.BlockAsync(customerId, id, ct));
    }

    [HttpPost("{id:guid}/unblock")]
    public async Task<IActionResult> Unblock(Guid id, CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.UnblockAsync(customerId, id, ct));
    }

    [HttpPost("{id:guid}/report-lost")]
    public async Task<IActionResult> ReportLost(Guid id, CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.ReportLostAsync(customerId, id, ct));
    }

    [HttpPost("{id:guid}/repayments")]
    public async Task<IActionResult> Repayment(
        Guid id,
        [FromBody] StartRepaymentRequest body,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        var repayment = await cards.StartRepaymentAsync(
            customerId, id, body.AccountId, body.Amount, idempotencyKey, ct);
        return StatusCode(201, repayment);
    }

    [HttpPost("{id:guid}/repayments/{repaymentId:guid}/confirm")]
    public async Task<IActionResult> ConfirmRepayment(
        Guid id,
        Guid repaymentId,
        [FromHeader(Name = "X-SCA-Token")] string? scaToken,
        CancellationToken ct)
    {
        var customerId = CurrentCustomer.RequireCustomerId(User);
        return Ok(await cards.ConfirmRepaymentAsync(customerId, id, repaymentId, scaToken, ct));
    }
}

public sealed record OrderCardRequest(
    CardType? Type,
    Guid? AccountId,
    decimal? RequestedCreditLimit,
    Guid? ReplacesCardId);

public sealed record UpdateCardLimitsRequest(decimal? PerTransactionAmount, decimal? DailyAmount);
public sealed record StartRepaymentRequest(Guid AccountId, decimal Amount);

[Route("network/v1/authorizations")]
[AllowAnonymous]
public sealed class CardNetworkController(CardService cards) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Authorize([FromBody] NetworkAuthorizationRequest body, CancellationToken ct)
    {
        var result = await cards.AuthorizeAsync(
            body.NetworkRequestId,
            body.Pan,
            body.Amount,
            body.Currency,
            body.MerchantName,
            body.MerchantCountry,
            ct);
        return Ok(new
        {
            authorizationId = result.AuthorizationId,
            result = result.Result,
            reasonCode = result.ReasonCode
        });
    }

    [HttpPost("{id:guid}/completion")]
    public async Task<IActionResult> Complete(Guid id, [FromBody] NetworkCompletionRequest body, CancellationToken ct) =>
        Ok(await cards.CompleteAsync(id, body.FinalAmount, ct));

    [HttpPost("{id:guid}/cancellation")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        Ok(await cards.CancelAsync(id, ct));
}

[Route("internal/cards")]
[AllowAnonymous]
public sealed class CardsInternalController(ICardsInternalApi cards) : ControllerBase
{
    [HttpGet("customers/{customerId:guid}/cards")]
    public Task<IReadOnlyList<CustomerCardResponse>> CustomerCards(Guid customerId, CancellationToken ct) =>
        cards.GetCustomerCardsAsync(customerId, ct);

    [HttpGet("credit-purchases")]
    public Task<IReadOnlyList<CompletedCreditPurchaseResponse>> CompletedCreditPurchases(
        [FromQuery] DateTimeOffset from,
        [FromQuery] DateTimeOffset to,
        CancellationToken ct) =>
        cards.GetCompletedCreditPurchasesAsync(from, to, ct);
}

public sealed record NetworkAuthorizationRequest(
    string NetworkRequestId,
    string Pan,
    decimal Amount,
    string Currency,
    string MerchantName,
    string MerchantCountry);

public sealed record NetworkCompletionRequest(decimal? FinalAmount);

internal static class CurrentCustomer
{
    public static Guid RequireCustomerId(ClaimsPrincipal principal)
    {
        var customerId = principal.FindFirstValue("customer_id");
        return Guid.TryParse(customerId, out var id)
            ? id
            : throw new EBankException("UNAUTHORIZED", "A customer session is required.", 401);
    }
}
