using System.Security.Claims;
using EBank.Cards.Contracts.Enums;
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
        if (body.Type != CardType.DEBIT || body.AccountId is null)
            throw new EBankException("VALIDATION_ERROR", "A debit card accountId is required.", 400);

        var customerId = CurrentCustomer.RequireCustomerId(User);
        var order = await cards.OrderDebitCardAsync(customerId, idempotencyKey, body.AccountId.Value, ct);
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
}

public sealed record OrderCardRequest(CardType? Type, Guid? AccountId, decimal? RequestedCreditLimit);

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
