using System.Security.Claims;
using EBank.BuildingBlocks.Errors;
using EBank.Kyc.Application;
using EBank.Kyc.Contracts.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Kyc.Api;

internal static class KycUserClaims
{
    public static Guid GetUserId(ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw, out var id))
            throw new EBankException("UNAUTHORIZED", "Valid user identity claim is required.", 401);
        return id;
    }
}

/// <summary>
/// Spec §6.10.1: Customer KYC endpoints (/api/v1/kyc/customers/{customerId}/...).
/// </summary>
[ApiController]
[Route("api/v1/kyc/customers/{customerId:guid}")]
[Authorize]
public sealed class CustomerKycController(KycCaseService caseService) : ControllerBase
{
    [HttpGet("case")]
    public async Task<IActionResult> GetCurrentCase([FromRoute] Guid customerId, CancellationToken ct)
    {
        return Ok(await caseService.GetCurrentCaseAsync(customerId, ct));
    }

    [HttpPost("cases")]
    public async Task<IActionResult> StartNewCase([FromRoute] Guid customerId, CancellationToken ct)
    {
        var userId = KycUserClaims.GetUserId(User);
        var created = await caseService.StartNewOnboardingCaseAsync(customerId, userId, ct);
        return StatusCode(201, created);
    }

    [HttpPost("documents")]
    [RequestSizeLimit(10 * 1024 * 1024 + 4096)]
    public async Task<IActionResult> UploadDocument(
        [FromRoute] Guid customerId,
        [FromForm] DocType type,
        [FromForm] IFormFile file,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            throw new EBankException("VALIDATION_ERROR", "File is required.", 400);

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);

        var uploaded = await caseService.UploadDocumentAsync(
            customerId,
            type,
            file.FileName,
            file.ContentType,
            ms.ToArray(),
            ct);
        return StatusCode(201, uploaded);
    }

    [HttpGet("documents")]
    public async Task<IActionResult> GetDocuments([FromRoute] Guid customerId, CancellationToken ct)
    {
        return Ok(await caseService.GetCaseDocumentsAsync(customerId, ct));
    }

    [HttpPost("case/submit")]
    public async Task<IActionResult> SubmitCase([FromRoute] Guid customerId, CancellationToken ct)
    {
        var updated = await caseService.SubmitCaseAsync(customerId, ct);
        return Accepted(new
        {
            id = updated.Id,
            status = updated.Status.ToString(),
            label = updated.GetCustomerLabel()
        });
    }
}

/// <summary>
/// Spec §6.10.2: Back-office KYC review & audit endpoints (/api/v1/kyc/cases/...).
/// </summary>
[ApiController]
[Route("api/v1/kyc/cases")]
[Authorize]
public sealed class BackOfficeKycController(KycReviewService reviewService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetQueue(
        [FromQuery] CaseStatus? status,
        [FromQuery] RiskLevel? riskLevel,
        [FromQuery] CaseType? type,
        [FromQuery] SubjectType? subjectType,
        [FromQuery] string? q,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default)
    {
        var (items, total) = await reviewService.GetQueueAsync(status, riskLevel, type, subjectType, q, page, size, ct);
        return Ok(new { items, totalCount = total, page, size = Math.Clamp(size, 1, 50) });
    }

    [HttpGet("{caseId:guid}")]
    public async Task<IActionResult> GetCaseDetails([FromRoute] Guid caseId, CancellationToken ct)
    {
        var officerId = KycUserClaims.GetUserId(User);
        return Ok(await reviewService.GetCaseDetailsAsync(caseId, officerId, ct));
    }

    [HttpGet("{caseId:guid}/documents/{documentId:guid}/content")]
    public async Task<IActionResult> ViewDocument(
        [FromRoute] Guid caseId,
        [FromRoute] Guid documentId,
        CancellationToken ct)
    {
        var officerId = KycUserClaims.GetUserId(User);
        var (content, contentType, fileName) = await reviewService.GetDocumentContentAsync(caseId, documentId, officerId, ct);
        return File(content, contentType, fileName);
    }

    [HttpPost("{caseId:guid}/checks/{checkId:guid}/clear")]
    public async Task<IActionResult> ClearHit(
        [FromRoute] Guid caseId,
        [FromRoute] Guid checkId,
        [FromBody] ClearHitRequest request,
        CancellationToken ct)
    {
        var officerId = KycUserClaims.GetUserId(User);
        return Ok(await reviewService.ClearHitAsync(caseId, checkId, officerId, request, ct));
    }

    [HttpPost("{caseId:guid}/decisions")]
    public async Task<IActionResult> SubmitDecision(
        [FromRoute] Guid caseId,
        [FromBody] SubmitDecisionRequest request,
        CancellationToken ct)
    {
        var officerId = KycUserClaims.GetUserId(User);
        var res = await reviewService.SubmitDecisionAsync(caseId, officerId, request, ct);
        return StatusCode(201, res);
    }

    [HttpGet("{caseId:guid}/audit")]
    public async Task<IActionResult> GetAuditTrail(
        [FromRoute] Guid caseId,
        [FromQuery] string format = "json",
        CancellationToken ct = default)
    {
        if (string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase))
        {
            var pdfBytes = await reviewService.ExportAuditTrailPdfAsync(caseId, ct);
            return File(pdfBytes, "application/pdf", $"kyc-audit-{caseId}.pdf");
        }

        return Ok(await reviewService.GetAuditTrailAsync(caseId, ct));
    }
}
