using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;

namespace EBank.Cbs.Application;

public sealed record LoginTokens(string AccessToken, int ExpiresIn, string RefreshToken);
public sealed record AccessTokenResult(string AccessToken, int ExpiresIn);

/// <summary>CBS-06 / F6: login with password (checked by CRM) and one-time code, sessions with 15-minute inactivity (BR-15).</summary>
public sealed class AuthService(
    ICbsRepository repository,
    ICrmInternalApi crm,
    ScaService sca,
    TokenService tokens,
    IEventBus eventBus,
    IClock clock)
{
    public static readonly TimeSpan InactivityTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The city of a login is not part of the login request and the project has no geolocation provider,
    /// so NEW_DEVICE_LOGIN carries this value (decision logged in docs/decisions.md).
    /// </summary>
    public const string UnknownCity = "Unknown";

    /// <summary>POST /api/v1/auth/login. Every failure gives the same neutral "Sign-in failed." (6C).</summary>
    public async Task<Guid> LoginAsync(string email, string password, string deviceName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(deviceName))
            throw CbsErrors.Validation("E-mail, password and device name are required.");

        AuthenticateUserResponse user;
        try
        {
            user = await crm.AuthenticateUserAsync(new AuthenticateUserRequest(email, password), ct);
        }
        catch (EBankException ex) when (ex.StatusCode is 401 or 403 or 404)
        {
            throw CbsErrors.SignInFailed(); // INVALID_CREDENTIALS, USER_LOCKED or CUSTOMER_NOT_FOUND from CRM (§7.5.3)
        }

        // Employees log in with the same flow (F6). They have no customer, and their role goes into the token.
        var employee = await repository.GetEmployeeAsync(user.UserId, ct);
        if (user.UserStatus != UserStatus.ACTIVE
            || (employee is null && user.CustomerStatus is CustomerStatus.BLOCKED or CustomerStatus.CLOSED))
            throw CbsErrors.SignInFailed();

        var customerId = employee is null ? user.CustomerId : (Guid?)null;
        var challenge = await sca.CreateChallengeAsync(user.UserId, customerId, OtpPurpose.LOGIN, null, deviceName.Trim(), ct);
        return challenge.Id;
    }

    /// <summary>POST /api/v1/auth/verify: checks the code, creates the Session and updates UserDevice.</summary>
    public async Task<LoginTokens> VerifyLoginAsync(Guid challengeId, string code, CancellationToken ct = default)
    {
        var existing = await repository.GetChallengeAsync(challengeId, ct);
        if (existing is null || existing.Purpose != OtpPurpose.LOGIN) throw CbsErrors.ScaCodeInvalid();

        var challenge = await sca.VerifyCodeAsync(challengeId, code, null, ct);
        var now = clock.UtcNow;

        var refreshToken = Secrets.NewToken();
        var session = new Session
        {
            Id = Guid.NewGuid(),
            UserId = challenge.UserId,
            CustomerId = challenge.CustomerId,
            RefreshTokenHash = Secrets.Sha256(refreshToken),
            DeviceName = challenge.DeviceName,
            CreatedAt = now,
            LastActivityAt = now
        };
        repository.Add(session);

        var deviceName = challenge.DeviceName ?? string.Empty;
        var device = await repository.GetDeviceAsync(challenge.UserId, deviceName, ct);
        var isNewDevice = device is null;
        if (device is null)
            repository.Add(new UserDevice { Id = Guid.NewGuid(), UserId = challenge.UserId, DeviceName = deviceName, FirstSeenAt = now, LastSeenAt = now });
        else
            device.LastSeenAt = now;

        await repository.SaveChangesAsync(ct);

        if (isNewDevice)
            await eventBus.PublishAsync("cbs", new NewDeviceLoginEvent(challenge.UserId, deviceName, UnknownCity), ct);

        var role = (await repository.GetEmployeeAsync(session.UserId, ct))?.Role;
        var accessToken = tokens.CreateAccessToken(session.UserId, session.CustomerId, session.Id, role);
        return new LoginTokens(accessToken, tokens.ExpiresInSeconds, refreshToken);
    }

    /// <summary>POST /api/v1/auth/refresh: refused when the last activity was more than 15 minutes ago (BR-15).</summary>
    public async Task<AccessTokenResult> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) throw CbsErrors.SessionExpired();
        var session = await repository.GetSessionByRefreshTokenHashAsync(Secrets.Sha256(refreshToken), ct);
        await EnsureSessionActiveAsync(session, ct);

        var role = (await repository.GetEmployeeAsync(session!.UserId, ct))?.Role;
        var accessToken = tokens.CreateAccessToken(session.UserId, session.CustomerId, session.Id, role);
        return new AccessTokenResult(accessToken, tokens.ExpiresInSeconds);
    }

    /// <summary>POST /api/v1/auth/logout: ends the session at once.</summary>
    public async Task LogoutAsync(string refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;
        var session = await repository.GetSessionByRefreshTokenHashAsync(Secrets.Sha256(refreshToken), ct);
        if (session is null || session.EndedAt is not null) return;
        session.EndedAt = clock.UtcNow;
        await repository.SaveChangesAsync(ct);
    }

    /// <summary>Called on every authenticated CBS request: checks the session and records the activity.</summary>
    public async Task TouchSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await repository.GetSessionAsync(sessionId, ct);
        await EnsureSessionActiveAsync(session, ct);
        session!.LastActivityAt = clock.UtcNow;
        await repository.SaveChangesAsync(ct);
    }

    private async Task EnsureSessionActiveAsync(Session? session, CancellationToken ct)
    {
        if (session is null || session.EndedAt is not null) throw CbsErrors.SessionExpired();
        if (clock.UtcNow - session.LastActivityAt > InactivityTimeout)
        {
            session.EndedAt = clock.UtcNow;
            await repository.SaveChangesAsync(ct);
            throw CbsErrors.SessionExpired();
        }
    }
}
