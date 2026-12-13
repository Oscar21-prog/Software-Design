using System.Security.Claims;
using System.Text;
using EBank.BuildingBlocks.Time;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EBank.Cbs.Application;

/// <summary>Values of the "Jwt" configuration section, shared with the Host's JWT validation.</summary>
public sealed record CbsJwtOptions(string Issuer, string Audience, string Secret, int AccessTokenMinutes = 5);

/// <summary>Claim names written into the access token.</summary>
public static class CbsClaims
{
    public const string Subject = "sub";
    public const string SessionId = "session_id";
    public const string CustomerId = "customer_id";
    /// <summary>Employee role (F6: "puts the employee role into the token at login"). Read by every back-office API.</summary>
    public const string Role = "role";
}

/// <summary>NFR-1 / BR-15: access tokens valid 5 minutes.</summary>
public sealed class TokenService(CbsJwtOptions options, IClock clock)
{
    public int ExpiresInSeconds => options.AccessTokenMinutes * 60;

    public string CreateAccessToken(Guid userId, Guid? customerId, Guid sessionId, string? employeeRole = null)
    {
        var claims = new List<Claim>
        {
            new(CbsClaims.Subject, userId.ToString()),
            new(CbsClaims.SessionId, sessionId.ToString())
        };
        if (customerId is not null) claims.Add(new Claim(CbsClaims.CustomerId, customerId.Value.ToString()));
        if (employeeRole is not null) claims.Add(new Claim(CbsClaims.Role, employeeRole));

        var now = clock.UtcNow.UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now,
            IssuedAt = now,
            Expires = now.AddMinutes(options.AccessTokenMinutes),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Secret)), SecurityAlgorithms.HmacSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
