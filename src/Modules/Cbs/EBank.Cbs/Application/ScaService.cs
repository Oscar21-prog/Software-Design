using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>
/// One-time codes and scaTokens (CBS-06, BR-04, F6). A code has 6 digits, is valid 5 minutes and allows 3 attempts.
/// At most 3 codes per user and purpose in 15 minutes (F6 alternative 6B).
/// </summary>
public sealed class ScaService(ICbsRepository repository, IEventBus eventBus, IClock clock)
{
    public static readonly TimeSpan CodeValidity = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ScaTokenValidity = TimeSpan.FromMinutes(5);
    public const int MaxAttempts = 3;
    public const int MaxCodesPerWindow = 3;
    public static readonly TimeSpan CodeWindow = TimeSpan.FromMinutes(15);

    internal async Task<OtpChallenge> CreateChallengeAsync(
        Guid userId, Guid? customerId, OtpPurpose purpose, Guid? referenceId, string? deviceName, CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (await repository.CountChallengesSinceAsync(userId, purpose, now - CodeWindow, ct) >= MaxCodesPerWindow)
            throw CbsErrors.Validation("Too many codes requested. Try again in 15 minutes.");

        var code = Secrets.NewOtpCode();
        var challenge = new OtpChallenge
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CustomerId = customerId,
            Purpose = purpose,
            ReferenceId = referenceId,
            DeviceName = deviceName,
            Status = OtpChallengeStatus.PENDING,
            CreatedAt = now,
            ExpiresAt = now + CodeValidity
        };
        challenge.CodeHash = HashCode(challenge.Id, code);
        repository.Add(challenge);
        await repository.SaveChangesAsync(ct);

        await eventBus.PublishAsync("cbs", new OtpRequestedEvent(userId, code, purpose), ct);
        return challenge;
    }

    /// <summary>Checks a code. Wrong codes are counted; the third wrong one sets the challenge to FAILED.</summary>
    internal async Task<OtpChallenge> VerifyCodeAsync(Guid challengeId, string code, Guid? expectedUserId, CancellationToken ct)
    {
        var challenge = await repository.GetChallengeAsync(challengeId, ct);
        if (challenge is null || (expectedUserId is not null && challenge.UserId != expectedUserId))
            throw CbsErrors.ScaCodeInvalid();
        if (challenge.Status != OtpChallengeStatus.PENDING)
            throw CbsErrors.ScaCodeInvalid("This code can no longer be used. Request a new one.");

        if (clock.UtcNow >= challenge.ExpiresAt)
        {
            challenge.Status = OtpChallengeStatus.EXPIRED;
            await repository.SaveChangesAsync(ct);
            throw CbsErrors.ScaCodeInvalid("The code has expired. Request a new one.");
        }

        if (HashCode(challenge.Id, code) != challenge.CodeHash)
        {
            challenge.Attempts++;
            if (challenge.Attempts >= MaxAttempts) challenge.Status = OtpChallengeStatus.FAILED;
            await repository.SaveChangesAsync(ct);
            if (challenge.Status == OtpChallengeStatus.FAILED && challenge.Purpose == OtpPurpose.PAYMENT && challenge.ReferenceId is Guid paymentId)
                await FailPaymentAsync(paymentId, ct);
            throw CbsErrors.ScaCodeInvalid();
        }

        challenge.Status = OtpChallengeStatus.VERIFIED;
        await repository.SaveChangesAsync(ct);
        return challenge;
    }

    /// <summary>
    /// F2 alternative 2B: the third wrong code for a payment sets the payment to FAILED and publishes
    /// TRANSACTION_FAILED (SCA_FAILED). No funds were reserved yet, so a FAILED transaction is only recorded.
    /// </summary>
    private async Task FailPaymentAsync(Guid paymentId, CancellationToken ct)
    {
        var payment = await repository.GetPaymentAsync(paymentId, ct);
        if (payment is null || payment.Status != PaymentStatus.DRAFT) return;
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct);
        if (source is null) return;

        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            AccountId = source.Id,
            Type = Enum.Parse<TransactionType>(payment.Type.ToString()),
            Status = TransactionStatus.FAILED,
            Amount = -(payment.TotalDebit - payment.Fee),
            Currency = source.Currency,
            PaymentId = payment.Id,
            CounterpartyName = payment.BeneficiaryName,
            CounterpartyIban = payment.BeneficiaryIban,
            CounterpartyCountry = Iban.CountryOf(payment.BeneficiaryIban),
            CreatedAt = clock.UtcNow
        };
        repository.Add(transaction);
        payment.TransactionId = transaction.Id;
        payment.Status = PaymentStatus.FAILED;
        await repository.SaveChangesAsync(ct);
        await eventBus.PublishAsync("cbs", new TransactionFailedEvent(payment.CreatedById, payment.Id, transaction.Id,
            payment.Amount, payment.Currency, payment.BeneficiaryName, TransactionFailedReason.SCA_FAILED), ct);
    }

    /// <summary>POST /api/v1/sca/challenges: code for an operation (not for LOGIN, which uses /auth/login).</summary>
    public async Task<Guid> CreateOperationChallengeAsync(Guid userId, OtpPurpose purpose, Guid referenceId, CancellationToken ct = default)
    {
        if (purpose == OtpPurpose.LOGIN)
            throw CbsErrors.Validation("Use /api/v1/auth/login for a login code.");
        var challenge = await CreateChallengeAsync(userId, null, purpose, referenceId, null, ct);
        return challenge.Id;
    }

    /// <summary>POST /api/v1/sca/challenges/{id}/verify: returns a single-use scaToken bound to purpose and reference.</summary>
    public async Task<string> VerifyOperationChallengeAsync(Guid userId, Guid challengeId, string code, CancellationToken ct = default)
    {
        var existing = await repository.GetChallengeAsync(challengeId, ct);
        if (existing is null || existing.Purpose == OtpPurpose.LOGIN)
            throw CbsErrors.ScaCodeInvalid();

        var challenge = await VerifyCodeAsync(challengeId, code, userId, ct);
        var token = Secrets.NewToken();
        challenge.ScaTokenHash = Secrets.Sha256(token);
        challenge.ScaTokenExpiresAt = clock.UtcNow + ScaTokenValidity;
        await repository.SaveChangesAsync(ct);
        return token;
    }

    /// <summary>
    /// Validates and consumes a scaToken (POST /internal/cbs/sca/validate and X-SCA-Token header).
    /// Throws SCA_CODE_INVALID if unknown, expired, used, or bound to another purpose, reference or user.
    /// </summary>
    public async Task ConsumeScaTokenAsync(string? scaToken, OtpPurpose purpose, Guid referenceId, Guid? expectedUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(scaToken)) throw CbsErrors.ScaRequired();

        var challenge = await repository.GetChallengeByScaTokenHashAsync(Secrets.Sha256(scaToken), ct);
        if (challenge is null
            || challenge.ScaTokenUsedAt is not null
            || challenge.ScaTokenExpiresAt is null || clock.UtcNow >= challenge.ScaTokenExpiresAt
            || challenge.Purpose != purpose
            || challenge.ReferenceId != referenceId
            || (expectedUserId is not null && challenge.UserId != expectedUserId))
            throw CbsErrors.ScaCodeInvalid();

        challenge.ScaTokenUsedAt = clock.UtcNow;
        await repository.SaveChangesAsync(ct);
    }

    private static string HashCode(Guid challengeId, string code) => Secrets.Sha256($"{challengeId:N}:{code}");
}
