using System.IO.Compression;
using System.Text;
using System.Text.Json;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed record UpdateConsentRequest(bool Granted);
public sealed record CreateDataRequestBody(DataRequestType Type);

/// <summary>
/// CRM-05: GDPR consents (C-BR-11), data export (C-BR-13) and erasure with 8-year retention (C-BR-14).
/// </summary>
public sealed class GdprService(
    CrmDbContext db,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<Consent> UpdateConsentAsync(
        Guid userId,
        ConsentPurpose purpose,
        bool granted,
        CancellationToken ct = default)
    {
        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        // C-BR-11: DATA_PROCESSING is required and cannot be switched off while the customer is not CLOSED.
        if (purpose == ConsentPurpose.DATA_PROCESSING && !granted && customer.Status != CustomerStatus.CLOSED)
            throw new EBankException("CONSENT_REQUIRED", "DATA_PROCESSING consent cannot be withdrawn while the customer relationship is active.", 422);

        var now = clock.UtcNow;
        var consent = await db.Consents
            .FirstOrDefaultAsync(c => c.CustomerId == customer.Id && c.Purpose == purpose, ct);

        var oldValue = consent?.Granted.ToString();
        if (consent is null)
        {
            consent = new Consent
            {
                CustomerId = customer.Id,
                Purpose = purpose,
                Granted = granted,
                GrantedAt = now
            };
            db.Consents.Add(consent);
        }
        else
        {
            consent.Granted = granted;
            consent.GrantedAt = now;
        }

        db.CustomerChangeLogs.Add(new CustomerChangeLog
        {
            CustomerId = customer.Id,
            ChangeType = ChangeType.CONSENT,
            Field = purpose.ToString(),
            OldValue = oldValue,
            NewValue = granted.ToString(),
            Actor = userId.ToString(),
            ActorType = ActorType.CUSTOMER,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("CRM", new ConsentChangedEvent(
            CustomerId: customer.Id,
            UserId: userId,
            Purpose: purpose,
            Granted: granted,
            ChangedAt: now
        ), ct);

        return consent;
    }

    public async Task<DataRequest> CreateDataRequestAsync(
        Guid userId,
        DataRequestType type,
        CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "User not found.", 404);

        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var now = clock.UtcNow;

        if (type == DataRequestType.EXPORT)
        {
            var profile = await db.PersonProfiles.FindAsync([customer.Id], ct);
            var addresses = await db.Addresses.Where(a => a.CustomerId == customer.Id).ToListAsync(ct);
            var consents = await db.Consents.Where(c => c.CustomerId == customer.Id).ToListAsync(ct);
            var history = await db.CustomerChangeLogs.Where(l => l.CustomerId == customer.Id).ToListAsync(ct);

            var exportPayload = JsonSerializer.Serialize(new
            {
                exportedAt = now,
                user = new { user.Id, user.Email, user.Status, user.CreatedAt },
                customer = new { customer.Id, customer.Type, customer.Status, customer.KycStatus, customer.DisplayName, customer.CreatedAt },
                profile,
                addresses,
                consents,
                history
            }, new JsonSerializerOptions { WriteIndented = true });

            var req = new DataRequest
            {
                CustomerId = customer.Id,
                Type = DataRequestType.EXPORT,
                Status = DataRequestStatus.COMPLETED,
                FileRef = $"exports/crm-{customer.Id}-{now:yyyyMMddHHmmss}.zip",
                ExportPayloadJson = exportPayload,
                CreatedAt = now,
                CompletedAt = now,
                ExpiresAt = now.AddDays(7)
            };

            db.DataRequests.Add(req);
            await db.SaveChangesAsync(ct);
            return req;
        }
        else
        {
            // C-BR-14: Erasure is only allowed when CLOSED and 8-year retention period has passed.
            var retentionEnd = customer.ClosedAt?.AddYears(8);
            if (customer.Status != CustomerStatus.CLOSED || retentionEnd is null || now < retentionEnd.Value)
            {
                var refused = new DataRequest
                {
                    CustomerId = customer.Id,
                    Type = DataRequestType.ERASURE,
                    Status = DataRequestStatus.REFUSED,
                    Reason = "RETENTION_OBLIGATION",
                    EligibleAt = retentionEnd ?? now.AddYears(8),
                    CreatedAt = now,
                    CompletedAt = now
                };
                db.DataRequests.Add(refused);
                await db.SaveChangesAsync(ct);
                return refused;
            }

            // Eligible for erasure: anonymize personal data
            var profile = await db.PersonProfiles.FindAsync([customer.Id], ct);
            if (profile is not null)
            {
                profile.FirstName = "ANONYMIZED";
                profile.LastName = "ANONYMIZED";
                profile.PersonalCode = null;
                profile.DateOfBirth = null;
                profile.Phone = "ANONYMIZED";
            }

            customer.DisplayName = "ANONYMIZED";
            user.Email = $"anonymized-{user.Id}@deleted.local";
            user.UpdatedAt = now;

            var completed = new DataRequest
            {
                CustomerId = customer.Id,
                Type = DataRequestType.ERASURE,
                Status = DataRequestStatus.COMPLETED,
                CreatedAt = now,
                CompletedAt = now
            };
            db.DataRequests.Add(completed);
            await db.SaveChangesAsync(ct);
            return completed;
        }
    }

    public async Task<IReadOnlyList<DataRequest>> GetDataRequestsAsync(Guid userId, CancellationToken ct = default)
    {
        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        return await db.DataRequests
            .Where(r => r.CustomerId == customer.Id)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<(byte[] ZipBytes, string FileName)> DownloadExportFileAsync(
        Guid userId,
        Guid requestId,
        CancellationToken ct = default)
    {
        var customer = await db.Customers
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Type == CustomerType.INDIVIDUAL, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer not found.", 404);

        var req = await db.DataRequests
            .FirstOrDefaultAsync(r => r.Id == requestId && r.CustomerId == customer.Id && r.Type == DataRequestType.EXPORT, ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Export request not found.", 404);

        if (req.Status != DataRequestStatus.COMPLETED || req.ExportPayloadJson is null)
            throw new EBankException("VALIDATION_ERROR", "Export file is not ready.", 400);

        if (req.ExpiresAt.HasValue && clock.UtcNow > req.ExpiresAt.Value)
            throw new EBankException("VALIDATION_ERROR", "Export download link has expired.", 400);

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var jsonEntry = archive.CreateEntry("crm-data.json");
            await using (var writer = new StreamWriter(jsonEntry.Open(), Encoding.UTF8))
                await writer.WriteAsync(req.ExportPayloadJson);

            var pdfEntry = archive.CreateEntry("crm-data-summary.pdf");
            await using (var writer = new StreamWriter(pdfEntry.Open(), Encoding.UTF8))
                await writer.WriteAsync($"E-Bank GDPR Data Export\nCustomer: {customer.Id}\nGenerated: {req.CompletedAt:O}\n\n{req.ExportPayloadJson}");
        }

        return (ms.ToArray(), $"ebank-gdpr-export-{requestId}.zip");
    }
}
