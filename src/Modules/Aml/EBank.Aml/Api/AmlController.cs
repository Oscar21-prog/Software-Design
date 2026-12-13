using System.Security.Claims;
using EBank.Aml.Application;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Aml.Api;

/// <summary>
/// AML back-office endpoints (AML-06..AML-11, AML-NFR-05; spec §11.8.2).
/// Accessible only to employees with the COMPLIANCE role.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/aml")]
public sealed class AmlController(AmlCaseService caseService) : ControllerBase
{
    private Guid RequireComplianceEmployeeId()
    {
        var role = User.FindFirst(ClaimTypes.Role)?.Value ?? User.FindFirst("role")?.Value;
        var isCompliance = string.Equals(role, "COMPLIANCE", StringComparison.OrdinalIgnoreCase)
                           || User.IsInRole("COMPLIANCE");

        if (!isCompliance)
            throw AmlErrors.PermissionDenied();

        var sub = User.FindFirst("sub")?.Value
                  ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst("employeeId")?.Value;

        if (!Guid.TryParse(sub, out var employeeId) || employeeId == Guid.Empty)
            throw new EBankException("UNAUTHORIZED", "Valid employee token is required.", 401);

        return employeeId;
    }

    [HttpGet("alerts")]
    public async Task<ActionResult<AlertQueuePageDto>> GetAlerts(
        [FromQuery] string? status = null,
        [FromQuery] string? ruleCode = null,
        [FromQuery] int? minScore = null,
        [FromQuery] int? maxScore = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? q = null,
        [FromQuery] string? sort = null,
        [FromQuery] int page = 0,
        [FromQuery] int size = 50,
        CancellationToken ct = default)
    {
        RequireComplianceEmployeeId();
        var result = await caseService.GetAlertQueueAsync(status, ruleCode, minScore, maxScore, from, to, q, sort, page, size, ct);
        return Ok(result);
    }

    [HttpPost("cases")]
    public async Task<ActionResult<AmlCaseDto>> TakeAlert(
        [FromBody] TakeAlertRequest request,
        CancellationToken ct = default)
    {
        var employeeId = RequireComplianceEmployeeId();
        var created = await caseService.TakeAlertAsync(request.AlertId, employeeId, ct);
        return Created($"/api/v1/aml/cases/{created.Id}", created);
    }

    [HttpGet("cases/{caseId:guid}")]
    public async Task<ActionResult<AmlCaseDetailsDto>> GetCaseDetails(
        [FromRoute] Guid caseId,
        CancellationToken ct = default)
    {
        RequireComplianceEmployeeId();
        var details = await caseService.GetCaseDetailsAsync(caseId, ct);
        return Ok(details);
    }

    [HttpPatch("cases/{caseId:guid}")]
    public async Task<ActionResult<AmlCaseDto>> CloseAsFalsePositive(
        [FromRoute] Guid caseId,
        [FromBody] CloseCaseRequest request,
        CancellationToken ct = default)
    {
        var employeeId = RequireComplianceEmployeeId();
        var updated = await caseService.ReleaseOrCloseFalsePositiveAsync(caseId, request, employeeId, ct);
        return Ok(updated);
    }

    [HttpPost("cases/{caseId:guid}/fiu-reports")]
    public async Task<ActionResult<FiuReportResponseDto>> ReportToFiu(
        [FromRoute] Guid caseId,
        [FromBody] ReportToFiuRequest request,
        CancellationToken ct = default)
    {
        var employeeId = RequireComplianceEmployeeId();
        var report = await caseService.ReportToFiuAsync(caseId, request, employeeId, ct);
        return StatusCode(StatusCodes.Status201Created, report);
    }
}
