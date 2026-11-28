using System.Security.Cryptography;
using System.Text;
using GenSW.Application.Accounts;
using GenSW.Infrastructure.Enrollment;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GenSW.Infrastructure.Catalog;

public enum PasswordResetResult { InvalidGrant, InvalidPassword, Completed }

public sealed class CatalogPasswordResets(
    CatalogDbContext catalog, CatalogBindings bindings, CatalogCredentialRevocation revocations,
    UserManager<CatalogUser> users, EnrollmentDelivery delivery, TimeProvider clock, ILogger<CatalogPasswordResets> logger)
{
    public const int CodeLength = 43;

    public async Task IssueAsync(Guid accountId, Guid operatorId, CancellationToken ct)
    {
        await using var transaction = await catalog.Database.BeginTransactionAsync(bindings.TransactionIsolation, ct);
        var subjectId = await catalog.Accounts.AsNoTracking()
            .Where(account => account.Id == accountId && account.Confirmed)
            .Select(account => (Guid?)account.SubjectId).SingleOrDefaultAsync(ct);
        if (subjectId is null || !await bindings.LockSubjectAsync(subjectId.Value, ct))
            return;
        var email = await catalog.Users.AsNoTracking()
            .Where(user => user.Id == subjectId && user.IsActive && user.EmailConfirmed)
            .Select(user => user.Email).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(email))
            return;

        var now = clock.GetUtcNow();
        await catalog.Set<CatalogPasswordResetGrant>()
            .Where(row => row.SubjectId == subjectId && row.ReplacedAtUtc == null && row.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ReplacedAtUtc, (DateTimeOffset?)now), ct);

        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var grant = new CatalogPasswordResetGrant
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            SubjectId = subjectId.Value,
            IssuedBySubjectId = operatorId,
            Digest = Digest(code),
            IssuedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(15),
        };
        catalog.Add(grant);
        await catalog.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Operator {OperatorId} issued password reset grant {GrantId} for ERP account {AccountId}.",
            operatorId, grant.Id, accountId);
        try
        {
            await delivery.SendPasswordResetAsync(grant.Id, email, code, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Password reset delivery failed for grant {GrantId}. A platform operator can issue a replacement.",
                grant.Id);
        }
    }

    public async Task<PasswordResetResult> CompleteAsync(
        Guid grantId, string code, string password, CancellationToken ct)
    {
        if (code.Length != CodeLength)
            return PasswordResetResult.InvalidGrant;

        var digest = Digest(code);
        var grants = catalog.Set<CatalogPasswordResetGrant>();
        var candidate = await grants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == grantId, ct);
        if (!Matches(candidate, digest, clock.GetUtcNow()))
            return PasswordResetResult.InvalidGrant;

        await using var transaction = await catalog.Database.BeginTransactionAsync(bindings.TransactionIsolation, ct);
        // Reset, login, refresh and grant replacement serialize on the same catalog principal.
        // Disposing the transaction rolls the revocations back if the grant or password is refused.
        if (!await revocations.LockAndRevokeSessionsAsync(candidate!.SubjectId, ct))
            return PasswordResetResult.InvalidGrant;

        var grant = await grants.SingleAsync(row => row.Id == grantId, ct);
        var now = clock.GetUtcNow();
        if (!Matches(grant, digest, now))
            return PasswordResetResult.InvalidGrant;

        var user = await catalog.Users.SingleAsync(row => row.Id == candidate.SubjectId, ct);
        if (!user.IsActive || !user.EmailConfirmed)
            return PasswordResetResult.InvalidGrant;

        foreach (var validator in users.PasswordValidators)
        {
            if (!(await validator.ValidateAsync(users, user, password)).Succeeded)
                return PasswordResetResult.InvalidPassword;
        }

        user.PasswordHash = users.PasswordHasher.HashPassword(user, password);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        grant.ConsumedAtUtc = now;
        grant.ConsumedBySubjectId = user.Id;
        if (!(await users.UpdateAsync(user)).Succeeded)
            throw new AccountUnavailableException();

        await catalog.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Principal {SubjectId} redeemed password reset grant {GrantId} for ERP account {AccountId}.",
            user.Id, grantId, grant.AccountId);
        return PasswordResetResult.Completed;
    }

    private static byte[] Digest(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));

    private static bool Matches(CatalogPasswordResetGrant? grant, byte[] digest, DateTimeOffset now) =>
        grant is { ConsumedAtUtc: null, ReplacedAtUtc: null } && grant.ExpiresAtUtc > now &&
        CryptographicOperations.FixedTimeEquals(grant.Digest, digest);
}
