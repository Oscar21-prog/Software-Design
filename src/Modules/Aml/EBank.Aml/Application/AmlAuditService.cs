using System.Text.Json;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Time;

namespace EBank.Aml.Application;

/// <summary>
/// Append-only case audit service (AML-12; spec §11.2, §11.3.2, §11.7.2).
/// AuditEntry rows can only be created and read, never modified or deleted.
/// </summary>
public sealed class AmlAuditService(IAmlRepository repository, IClock clock)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Stages an AuditEntry in the current unit of work (for atomic commits alongside case changes).
    /// </summary>
    public AuditEntry Append(
        Guid employeeId,
        string action,
        string entityType,
        Guid entityId,
        object? oldValue,
        object? newValue)
    {
        if (employeeId == Guid.Empty) throw AmlErrors.Validation("employeeId is required for audit entries.");
        if (string.IsNullOrWhiteSpace(action)) throw AmlErrors.Validation("action is required for audit entries.");
        if (string.IsNullOrWhiteSpace(entityType)) throw AmlErrors.Validation("entityType is required for audit entries.");
        if (entityId == Guid.Empty) throw AmlErrors.Validation("entityId is required for audit entries.");

        var entry = new AuditEntry
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            Action = action.Trim(),
            EntityType = entityType.Trim(),
            EntityId = entityId,
            OldValue = oldValue is null ? null : JsonSerializer.Serialize(oldValue, JsonOptions),
            NewValue = newValue is null ? null : JsonSerializer.Serialize(newValue, JsonOptions),
            CreatedAt = clock.UtcNow
        };

        repository.Add(entry);
        return entry;
    }

    /// <summary>
    /// Appends and persists an AuditEntry immediately.
    /// </summary>
    public async Task<AuditEntry> RecordAsync(
        Guid employeeId,
        string action,
        string entityType,
        Guid entityId,
        object? oldValue,
        object? newValue,
        CancellationToken ct = default)
    {
        var entry = Append(employeeId, action, entityType, entityId, oldValue, newValue);
        await repository.SaveChangesAsync(ct);
        return entry;
    }

    public Task<IReadOnlyList<AuditEntry>> GetTrailAsync(string entityType, Guid entityId, CancellationToken ct = default) =>
        repository.ListAuditEntriesAsync(entityType, entityId, ct);
}
