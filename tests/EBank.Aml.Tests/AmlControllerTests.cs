using System.Security.Claims;
using EBank.Aml.Api;
using EBank.Aml.Application;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Errors;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Aml.Tests;

public sealed class AmlControllerTests
{
    private static AmlController CreateController(AmlTestFixture fx, string? role, Guid? employeeId)
    {
        var claims = new List<Claim>();
        if (role is not null) claims.Add(new Claim(ClaimTypes.Role, role));
        if (employeeId.HasValue) claims.Add(new Claim("sub", employeeId.Value.ToString()));

        var identity = new ClaimsIdentity(claims, "TestAuth");
        var controller = new AmlController(fx.Cases)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(identity)
                }
            }
        };
        return controller;
    }

    [Fact]
    public async Task AML_NFR05_NonComplianceRole_Returns403PermissionDenied()
    {
        using var fx = new AmlTestFixture();
        var controller = CreateController(fx, role: "SUPPORT", employeeId: Guid.NewGuid());

        var act = () => controller.GetAlerts();

        var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex.StatusCode.Should().Be(403);
        ex.Code.Should().Be("PERMISSION_DENIED");
    }

    [Fact]
    public async Task AML_NFR05_MissingEmployeeSubClaim_Returns401Unauthorized()
    {
        using var fx = new AmlTestFixture();
        var controller = CreateController(fx, role: "COMPLIANCE", employeeId: null);

        var act = () => controller.GetAlerts();

        var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex.StatusCode.Should().Be(401);
        ex.Code.Should().Be("UNAUTHORIZED");
    }

    [Fact]
    public async Task AML_Endpoints_EndToEndFlow_QueueTakeDetailsReleaseAndFiuReport()
    {
        using var fx = new AmlTestFixture();
        var officerId = Guid.NewGuid();
        var controller = CreateController(fx, role: "COMPLIANCE", employeeId: officerId);

        var c1 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Customer One");
        var c2 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Customer Two");

        var s1 = await fx.Screening.ScreenAsync(fx.BuildRequest(c1.CustomerId, amountEur: 500.00m, country: "KP"));
        var s2 = await fx.Screening.ScreenAsync(fx.BuildRequest(c2.CustomerId, amountEur: 800.00m, country: "IR"));

        // 1. GET /api/v1/aml/alerts (AML-06)
        var queueResult = await controller.GetAlerts();
        var queueOk = queueResult.Result.Should().BeOfType<OkObjectResult>().Subject;
        var queuePage = queueOk.Value.Should().BeOfType<AlertQueuePageDto>().Subject;
        queuePage.TotalItems.Should().Be(2);

        // 2. POST /api/v1/aml/cases (AML-07) -> 201 + Location header
        var takeResult1 = await controller.TakeAlert(new TakeAlertRequest(s1.AlertId!.Value));
        var created1 = takeResult1.Result.Should().BeOfType<CreatedResult>().Subject;
        var case1 = created1.Value.Should().BeOfType<AmlCaseDto>().Subject;
        created1.Location.Should().Be($"/api/v1/aml/cases/{case1.Id}");

        // 3. GET /api/v1/aml/cases/{caseId} (AML-08)
        var detailsResult = await controller.GetCaseDetails(case1.Id);
        var detailsOk = detailsResult.Result.Should().BeOfType<OkObjectResult>().Subject;
        var details = detailsOk.Value.Should().BeOfType<AmlCaseDetailsDto>().Subject;
        details.Id.Should().Be(case1.Id);
        details.Customer.Name.Should().Be("Customer One");

        // 4. PATCH /api/v1/aml/cases/{caseId} (AML-09)
        var releaseResult = await controller.CloseAsFalsePositive(
            case1.Id,
            new CloseCaseRequest("CLOSED_FALSE_POSITIVE", "False positive confirmed"));
        var releaseOk = releaseResult.Result.Should().BeOfType<OkObjectResult>().Subject;
        releaseOk.Value.Should().BeOfType<AmlCaseDto>().Which.Status.Should().Be("CLOSED_FALSE_POSITIVE");

        // 5. POST /api/v1/aml/cases/{caseId}/fiu-reports (AML-10) -> 201
        var takeResult2 = await controller.TakeAlert(new TakeAlertRequest(s2.AlertId!.Value));
        var case2 = takeResult2.Result.Should().BeOfType<CreatedResult>().Subject
            .Value.Should().BeOfType<AmlCaseDto>().Subject;

        var reportResult = await controller.ReportToFiu(
            case2.Id,
            new ReportToFiuRequest("Confirmed suspicion", "Transfer to IR", null));
        var reportCreated = reportResult.Result.Should().BeOfType<ObjectResult>().Subject;
        reportCreated.StatusCode.Should().Be(StatusCodes.Status201Created);
        reportCreated.Value.Should().BeOfType<FiuReportResponseDto>().Which.FiuReportRef.Should().Be("FNTT-2026-000123");
    }
}
