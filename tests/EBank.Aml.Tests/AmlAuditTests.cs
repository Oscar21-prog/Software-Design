using EBank.BuildingBlocks.Errors;
using FluentAssertions;

namespace EBank.Aml.Tests;

public sealed class AmlAuditTests
{
    [Fact]
    public async Task AML12_RecordAsync_PersistsEmployeeActionValuesAndTimestamp()
    {
        using var f = new AmlTestFixture();
        var employeeId = Guid.NewGuid();
        var caseId = Guid.NewGuid();

        var entry = await f.Audit.RecordAsync(
            employeeId,
            "CASE_RELEASED",
            "AmlCase",
            caseId,
            new { status = "IN_REVIEW" },
            new { status = "CLOSED_FALSE_POSITIVE", comment = "Verified invoice" });

        entry.EmployeeId.Should().Be(employeeId);
        entry.Action.Should().Be("CASE_RELEASED");
        entry.EntityType.Should().Be("AmlCase");
        entry.EntityId.Should().Be(caseId);
        entry.OldValue.Should().Contain("IN_REVIEW");
        entry.NewValue.Should().Contain("CLOSED_FALSE_POSITIVE").And.Contain("Verified invoice");
        entry.CreatedAt.Should().Be(f.Clock.UtcNow);
        f.Db.AuditEntries.Should().ContainSingle(e => e.Id == entry.Id);
    }

    [Fact]
    public async Task AML12_GetTrailAsync_ReturnsEntriesChronologicallyForEntityOnly()
    {
        using var f = new AmlTestFixture();
        var emp = Guid.NewGuid();
        var caseA = Guid.NewGuid();
        var caseB = Guid.NewGuid();

        await f.Audit.RecordAsync(emp, "CASE_TAKEN", "AmlCase", caseA, null, new { status = "IN_REVIEW" });
        f.Clock.Advance(TimeSpan.FromMinutes(3));
        await f.Audit.RecordAsync(emp, "CASE_TAKEN", "AmlCase", caseB, null, new { status = "IN_REVIEW" });
        f.Clock.Advance(TimeSpan.FromMinutes(2));
        await f.Audit.RecordAsync(emp, "CASE_REPORTED", "AmlCase", caseA, new { status = "IN_REVIEW" }, new { status = "CLOSED_REPORTED" });

        var trail = await f.Audit.GetTrailAsync("AmlCase", caseA);

        trail.Should().HaveCount(2);
        trail[0].Action.Should().Be("CASE_TAKEN");
        trail[1].Action.Should().Be("CASE_REPORTED");
        trail[1].CreatedAt.Should().BeAfter(trail[0].CreatedAt);
    }

    [Fact]
    public async Task AML12_AuditEntry_CannotBeModifiedOrDeleted()
    {
        using var f = new AmlTestFixture();
        var entry = await f.Audit.RecordAsync(Guid.NewGuid(), "CASE_TAKEN", "AmlCase", Guid.NewGuid(), null, new { status = "IN_REVIEW" });

        // Attempt to modify
        entry.Action = "TAMPERED";
        await f.Db.Invoking(db => db.SaveChangesAsync())
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*append-only*");

        // Revert modification and attempt to delete
        f.Db.Entry(entry).Reload();
        f.Db.AuditEntries.Remove(entry);
        await f.Db.Invoking(db => db.SaveChangesAsync())
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*append-only*");
    }

    [Fact]
    public async Task AML12_InvalidArguments_ThrowValidationError()
    {
        using var f = new AmlTestFixture();

        await f.Audit.Invoking(a => a.RecordAsync(Guid.Empty, "CASE_TAKEN", "AmlCase", Guid.NewGuid(), null, null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR" && e.StatusCode == 400);
        await f.Audit.Invoking(a => a.RecordAsync(Guid.NewGuid(), " ", "AmlCase", Guid.NewGuid(), null, null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR" && e.StatusCode == 400);
    }
}
