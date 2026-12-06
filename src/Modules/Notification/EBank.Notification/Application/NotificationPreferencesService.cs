using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Time;
using EBank.Notification.Domain;
using EBank.Notification.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Notification.Application;

public sealed record NotificationPreferenceDto(
    string Category,
    bool PushEnabled,
    bool EmailEnabled,
    bool SmsEnabled,
    bool Editable
);

public sealed record UpdateNotificationPreferenceRequest(
    bool? PushEnabled,
    bool? EmailEnabled,
    bool? SmsEnabled
);

public sealed record NotificationSettingsDto(
    string Language,
    DateTimeOffset UpdatedAt
);

public sealed record UpdateNotificationSettingsRequest(
    string? Language
);

public sealed record PushTokenDto(
    Guid Id,
    string DeviceId,
    string Platform,
    string Token,
    DateTimeOffset UpdatedAt
);

public sealed record RegisterPushTokenRequest(
    string? Platform,
    string? Token
);

public sealed class NotificationPreferencesService(NotificationDbContext db, IClock clock)
{
    private static readonly NotificationCategory[] OrderedCategories =
    [
        NotificationCategory.TRANSACTIONS,
        NotificationCategory.CARDS,
        NotificationCategory.LOANS,
        NotificationCategory.SECURITY,
        NotificationCategory.MARKETING
    ];

    public async Task<IReadOnlyList<NotificationPreferenceDto>> GetPreferencesAsync(Guid userId, CancellationToken ct = default)
    {
        var saved = await db.Preferences.AsNoTracking()
            .Where(x => x.UserId == userId)
            .ToDictionaryAsync(x => x.Category, ct);

        var contact = await db.Contacts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == userId, ct);
        var hasMarketingConsent = contact?.MarketingConsent ?? false;

        var result = new List<NotificationPreferenceDto>(OrderedCategories.Length);
        foreach (var cat in OrderedCategories)
        {
            if (cat == NotificationCategory.SECURITY)
            {
                result.Add(new NotificationPreferenceDto(cat.ToString(), true, true, true, Editable: false));
                continue;
            }

            if (saved.TryGetValue(cat, out var pref))
            {
                var editable = cat != NotificationCategory.MARKETING || hasMarketingConsent;
                result.Add(new NotificationPreferenceDto(
                    cat.ToString(),
                    pref.PushEnabled,
                    pref.EmailEnabled,
                    pref.SmsEnabled,
                    Editable: editable));
            }
            else
            {
                // Spec §12.7.1 defaults: push on, email on, SMS off; MARKETING all off
                var isMarketing = cat == NotificationCategory.MARKETING;
                result.Add(new NotificationPreferenceDto(
                    cat.ToString(),
                    PushEnabled: !isMarketing,
                    EmailEnabled: !isMarketing,
                    SmsEnabled: false,
                    Editable: !isMarketing || hasMarketingConsent));
            }
        }
        return result;
    }

    public async Task<NotificationPreferenceDto> UpdatePreferenceAsync(
        Guid userId, string rawCategory, UpdateNotificationPreferenceRequest req, CancellationToken ct = default)
    {
        if (!Enum.TryParse<NotificationCategory>(rawCategory, ignoreCase: true, out var category)
            || !Enum.IsDefined(category))
        {
            throw new EBankException("NOT_FOUND", $"Unknown notification category '{rawCategory}'.", 404);
        }

        if (req.PushEnabled is null || req.EmailEnabled is null || req.SmsEnabled is null)
        {
            throw new EBankException("VALIDATION_ERROR", "pushEnabled, emailEnabled and smsEnabled are required.", 400);
        }

        if (category == NotificationCategory.SECURITY)
        {
            throw new EBankException("CATEGORY_NOT_EDITABLE", "Security notifications cannot be turned off.", 422);
        }

        if (category == NotificationCategory.MARKETING)
        {
            var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct);
            if (contact is null || !contact.MarketingConsent)
            {
                throw new EBankException("CATEGORY_NOT_EDITABLE", "Give marketing consent in your profile before changing marketing preferences.", 422);
            }
        }

        var existing = await db.Preferences.FirstOrDefaultAsync(x => x.UserId == userId && x.Category == category, ct);
        if (existing is null)
        {
            existing = new NotificationPreference
            {
                UserId = userId,
                Category = category,
                PushEnabled = req.PushEnabled.Value,
                EmailEnabled = req.EmailEnabled.Value,
                SmsEnabled = req.SmsEnabled.Value
            };
            db.Preferences.Add(existing);
        }
        else
        {
            existing.PushEnabled = req.PushEnabled.Value;
            existing.EmailEnabled = req.EmailEnabled.Value;
            existing.SmsEnabled = req.SmsEnabled.Value;
        }

        await db.SaveChangesAsync(ct);

        return new NotificationPreferenceDto(
            category.ToString(),
            existing.PushEnabled,
            existing.EmailEnabled,
            existing.SmsEnabled,
            Editable: true);
    }

    public async Task<NotificationSettingsDto> GetSettingsAsync(Guid userId, CancellationToken ct = default)
    {
        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct);
        return settings is null
            ? new NotificationSettingsDto(NotificationLanguage.EN.ToString(), clock.UtcNow)
            : new NotificationSettingsDto(settings.Language.ToString(), settings.UpdatedAt);
    }

    public async Task<NotificationSettingsDto> UpdateSettingsAsync(
        Guid userId, UpdateNotificationSettingsRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Language)
            || !Enum.TryParse<NotificationLanguage>(req.Language, ignoreCase: true, out var lang)
            || !Enum.IsDefined(lang))
        {
            throw new EBankException("VALIDATION_ERROR", "language must be LT or EN.", 400);
        }

        var now = clock.UtcNow;
        var existing = await db.Settings.FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (existing is null)
        {
            existing = new NotificationSettings
            {
                UserId = userId,
                Language = lang,
                UpdatedAt = now
            };
            db.Settings.Add(existing);
        }
        else
        {
            existing.Language = lang;
            existing.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return new NotificationSettingsDto(existing.Language.ToString(), existing.UpdatedAt);
    }

    public async Task<PushTokenDto> RegisterPushTokenAsync(
        Guid userId, string deviceId, RegisterPushTokenRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId)
            || string.IsNullOrWhiteSpace(req.Token)
            || string.IsNullOrWhiteSpace(req.Platform)
            || !Enum.TryParse<DevicePlatform>(req.Platform, ignoreCase: true, out var platform)
            || !Enum.IsDefined(platform))
        {
            throw new EBankException("VALIDATION_ERROR", "deviceId, platform (IOS or ANDROID) and token are required.", 400);
        }

        var now = clock.UtcNow;
        var existing = await db.PushTokens.FirstOrDefaultAsync(x => x.UserId == userId && x.DeviceId == deviceId, ct);
        if (existing is null)
        {
            existing = new PushToken
            {
                UserId = userId,
                DeviceId = deviceId,
                Platform = platform,
                Token = req.Token.Trim(),
                UpdatedAt = now
            };
            db.PushTokens.Add(existing);
        }
        else
        {
            existing.Platform = platform;
            existing.Token = req.Token.Trim();
            existing.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return new PushTokenDto(existing.Id, existing.DeviceId, existing.Platform.ToString(), existing.Token, existing.UpdatedAt);
    }

    public async Task RemovePushTokenAsync(Guid userId, string deviceId, CancellationToken ct = default)
    {
        var existing = await db.PushTokens.FirstOrDefaultAsync(x => x.UserId == userId && x.DeviceId == deviceId, ct);
        if (existing is null)
        {
            throw new EBankException("NOT_FOUND", $"Push token for device '{deviceId}' was not found.", 404);
        }

        db.PushTokens.Remove(existing);
        await db.SaveChangesAsync(ct);
    }
}
