using EBank.Crm.Application;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Crm.Api;

[ApiController]
[Route("api/v1/registrations")]
public sealed class RegistrationController(RegistrationService registrationService) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> StartRegistration(
        [FromBody] StartRegistrationRequest request,
        CancellationToken ct)
    {
        var response = await registrationService.StartRegistrationAsync(request, ct);
        return StatusCode(201, response);
    }

    [HttpPost("complete")]
    public async Task<IActionResult> CompleteRegistration(
        [FromHeader(Name = "X-Registration-Token")] string? registrationToken,
        [FromBody] CompleteRegistrationRequest request,
        CancellationToken ct)
    {
        var token = registrationToken ?? string.Empty;
        var response = await registrationService.CompleteRegistrationAsync(token, request, ct);
        return Ok(response);
    }
}

[ApiController]
[Route("api/v1/admin/customers")]
public sealed class AdminCustomersController(CustomerStatusService statusService) : ControllerBase
{
    [HttpPost("{id:guid}/status-actions")]
    public async Task<IActionResult> ApplyStatusAction(
        [FromRoute] Guid id,
        [FromBody] CustomerStatusActionRequest request,
        CancellationToken ct)
    {
        var updated = await statusService.ApplyStatusActionAsync(id, request, "EMPLOYEE", ct);
        return Ok(new
        {
            id = updated.Id,
            status = updated.Status.ToString(),
            version = updated.Version
        });
    }
}

