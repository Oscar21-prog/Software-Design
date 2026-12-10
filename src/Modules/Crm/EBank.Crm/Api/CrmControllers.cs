using System.Security.Claims;
using EBank.BuildingBlocks.Errors;
using EBank.Crm.Application;
using EBank.Crm.Contracts.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Crm.Api;

internal static class CrmUserClaims
{
    public static Guid GetUserId(ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw, out var id))
            throw new EBankException("UNAUTHORIZED", "Valid user identity claim is required.", 401);
        return id;
    }

    public static string GetActorId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? "EMPLOYEE";
}

[ApiController]
[Route("api/v1/registrations")]
[AllowAnonymous]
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
[Route("api/v1/profile")]
[Authorize]
public sealed class ProfileController(ProfileService profileService, GdprService gdprService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetProfile(CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        return Ok(await profileService.GetProfileAsync(userId, ct));
    }

    [HttpPut]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        return Ok(await profileService.UpdateProfileAsync(userId, request, ct));
    }

    [HttpPut("contacts")]
    public async Task<IActionResult> UpdateContacts([FromBody] UpdateContactsRequest request, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var (email, phone) = await profileService.UpdateContactsAsync(userId, request, ct);
        return Ok(new { email, phone });
    }

    [HttpPut("language")]
    public async Task<IActionResult> UpdateLanguage([FromBody] UpdateLanguageRequest request, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        await profileService.UpdateLanguageAsync(userId, request.Language, ct);
        return Ok();
    }

    [HttpPut("consents/{purpose}")]
    public async Task<IActionResult> UpdateConsent(
        [FromRoute] ConsentPurpose purpose,
        [FromBody] UpdateConsentRequest request,
        CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var consent = await gdprService.UpdateConsentAsync(userId, purpose, request.Granted, ct);
        return Ok(consent);
    }

    [HttpPost("data-requests")]
    public async Task<IActionResult> CreateDataRequest([FromBody] CreateDataRequestBody request, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var created = await gdprService.CreateDataRequestAsync(userId, request.Type, ct);
        return StatusCode(201, created);
    }

    [HttpGet("data-requests")]
    public async Task<IActionResult> GetDataRequests(CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        return Ok(await gdprService.GetDataRequestsAsync(userId, ct));
    }

    [HttpGet("data-requests/{id:guid}/file")]
    public async Task<IActionResult> DownloadExportFile([FromRoute] Guid id, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var (zipBytes, fileName) = await gdprService.DownloadExportFileAsync(userId, id, ct);
        return File(zipBytes, "application/zip", fileName);
    }
}

[ApiController]
[Route("api/v1/companies")]
[Authorize]
public sealed class CompaniesController(CompanyService companyService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetMyCompanies(CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        return Ok(await companyService.GetMyCompaniesAsync(userId, ct));
    }

    [HttpPost]
    public async Task<IActionResult> CreateCompany([FromBody] CreateCompanyRequest request, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var created = await companyService.CreateCompanyAsync(userId, request, ct);
        return StatusCode(201, created);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetCompany([FromRoute] Guid id, CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        return Ok(await companyService.GetCompanyAsync(userId, id, ct));
    }

    [HttpPost("{id:guid}/representatives")]
    public async Task<IActionResult> AddRepresentative(
        [FromRoute] Guid id,
        [FromBody] AddRepresentativeRequest request,
        CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var rep = await companyService.AddRepresentativeAsync(userId, id, request, ct);
        return StatusCode(201, rep);
    }

    [HttpPatch("{id:guid}/representatives/{repId:guid}")]
    public async Task<IActionResult> EndRepresentativeRole(
        [FromRoute] Guid id,
        [FromRoute] Guid repId,
        [FromBody] EndRepresentativeRequest request,
        CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var rep = await companyService.EndRepresentativeRoleAsync(userId, id, repId, request.ValidTo, ct);
        return Ok(rep);
    }

    [HttpPost("{id:guid}/owners")]
    public async Task<IActionResult> AddBeneficialOwner(
        [FromRoute] Guid id,
        [FromBody] AddBeneficialOwnerRequest request,
        CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var owner = await companyService.AddBeneficialOwnerAsync(userId, id, request, ct);
        return StatusCode(201, owner);
    }

    [HttpPatch("{id:guid}/owners/{ownerId:guid}")]
    public async Task<IActionResult> UpdateBeneficialOwner(
        [FromRoute] Guid id,
        [FromRoute] Guid ownerId,
        [FromBody] UpdateBeneficialOwnerRequest request,
        CancellationToken ct)
    {
        var userId = CrmUserClaims.GetUserId(User);
        var owner = await companyService.UpdateBeneficialOwnerAsync(userId, id, ownerId, request, ct);
        return Ok(owner);
    }
}

[ApiController]
[Route("api/v1/admin/customers")]
[Authorize]
public sealed class AdminCustomersController(
    CustomerStatusService statusService,
    ProfileService profileService,
    Customer360Service customer360Service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> SearchCustomers(
        [FromQuery] string? q,
        [FromQuery] CustomerStatus? status,
        [FromQuery] CustomerType? type,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default)
    {
        return Ok(await customer360Service.SearchCustomersAsync(q, status, type, page, size, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetCustomer360([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await customer360Service.GetCustomer360Async(id, ct));
    }

    [HttpGet("{id:guid}/products")]
    public async Task<IActionResult> GetCustomerProducts([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await customer360Service.GetCustomerProductsAsync(id, ct));
    }

    [HttpGet("{id:guid}/history")]
    public async Task<IActionResult> GetCustomerHistory(
        [FromRoute] Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default)
    {
        return Ok(await customer360Service.GetCustomerHistoryAsync(id, page, size, ct));
    }

    [HttpPost("{id:guid}/status-actions")]
    public async Task<IActionResult> ApplyStatusAction(
        [FromRoute] Guid id,
        [FromBody] CustomerStatusActionRequest request,
        CancellationToken ct)
    {
        var actor = CrmUserClaims.GetActorId(User);
        var updated = await statusService.ApplyStatusActionAsync(id, request, actor, ct);
        return Ok(new
        {
            id = updated.Id,
            status = updated.Status.ToString(),
            version = updated.Version
        });
    }

    [HttpPut("{id:guid}/profile")]
    public async Task<IActionResult> AdminUpdateProfile(
        [FromRoute] Guid id,
        [FromBody] AdminUpdateProfileRequest request,
        CancellationToken ct)
    {
        var actor = CrmUserClaims.GetActorId(User);
        return Ok(await profileService.AdminUpdateProfileAsync(id, request, actor, ct));
    }

    [HttpGet("{id:guid}/notes")]
    public async Task<IActionResult> GetNotes([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await customer360Service.GetNotesAsync(id, ct));
    }

    [HttpPost("{id:guid}/notes")]
    public async Task<IActionResult> AddNote(
        [FromRoute] Guid id,
        [FromBody] AddNoteRequest request,
        CancellationToken ct)
    {
        var actor = CrmUserClaims.GetActorId(User);
        var note = await customer360Service.AddNoteAsync(id, actor, request.Text, ct);
        return StatusCode(201, note);
    }
}
