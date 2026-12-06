using System.Security.Claims;
using EBank.BuildingBlocks.Errors;
using EBank.Notification.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Notification.Api;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class NotificationController(NotificationPreferencesService service) : ControllerBase
{
    private Guid GetAuthenticatedCustomerUserId()
    {
        var tokenType = User.FindFirst("token_type")?.Value ?? User.FindFirst("type")?.Value;
        var role = User.FindFirst(ClaimTypes.Role)?.Value ?? User.FindFirst("role")?.Value;

        if (!string.IsNullOrEmpty(role) && !string.Equals(role, "CUSTOMER", StringComparison.OrdinalIgnoreCase))
        {
            throw new EBankException("UNAUTHORIZED", "Customer token is required.", 401);
        }
        if (!string.IsNullOrEmpty(tokenType) && string.Equals(tokenType, "EMPLOYEE", StringComparison.OrdinalIgnoreCase))
        {
            throw new EBankException("UNAUTHORIZED", "Customer token is required.", 401);
        }

        var sub = User.FindFirst("sub")?.Value
                  ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst("userId")?.Value;

        if (!Guid.TryParse(sub, out var userId))
        {
            throw new EBankException("UNAUTHORIZED", "Valid customer userId claim is required.", 401);
        }

        return userId;
    }

    [HttpGet("notification-preferences")]
    public async Task<ActionResult<IReadOnlyList<NotificationPreferenceDto>>> GetPreferences(CancellationToken ct)
    {
        var userId = GetAuthenticatedCustomerUserId();
        var items = await service.GetPreferencesAsync(userId, ct);
        return Ok(items);
    }

    [HttpPut("notification-preferences/{category}")]
    public async Task<ActionResult<NotificationPreferenceDto>> UpdatePreference(
        string category,
        [FromBody] UpdateNotificationPreferenceRequest request,
        CancellationToken ct)
    {
        var userId = GetAuthenticatedCustomerUserId();
        var updated = await service.UpdatePreferenceAsync(userId, category, request, ct);
        return Ok(updated);
    }

    [HttpGet("notification-settings")]
    public async Task<ActionResult<NotificationSettingsDto>> GetSettings(CancellationToken ct)
    {
        var userId = GetAuthenticatedCustomerUserId();
        var settings = await service.GetSettingsAsync(userId, ct);
        return Ok(settings);
    }

    [HttpPut("notification-settings")]
    public async Task<ActionResult<NotificationSettingsDto>> UpdateSettings(
        [FromBody] UpdateNotificationSettingsRequest request,
        CancellationToken ct)
    {
        var userId = GetAuthenticatedCustomerUserId();
        var updated = await service.UpdateSettingsAsync(userId, request, ct);
        return Ok(updated);
    }

    [HttpPut("push-tokens/{deviceId}")]
    public async Task<ActionResult<PushTokenDto>> RegisterPushToken(
        string deviceId,
        [FromBody] RegisterPushTokenRequest request,
        CancellationToken ct)
    {
        var userId = GetAuthenticatedCustomerUserId();
        var saved = await service.RegisterPushTokenAsync(userId, deviceId, request, ct);
        return Ok(saved);
    }

    [HttpDelete("push-tokens/{deviceId}")]
    public async Task<IActionResult> RemovePushToken(string deviceId, CancellationToken ct)
    {
        var userId = GetAuthenticatedCustomerUserId();
        await service.RemovePushTokenAsync(userId, deviceId, ct);
        return NoContent();
    }
}
