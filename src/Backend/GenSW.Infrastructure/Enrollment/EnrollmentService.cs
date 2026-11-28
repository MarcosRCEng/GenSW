using GenSW.Infrastructure.Accounts;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GenSW.Infrastructure.Enrollment;

public sealed class EnrollmentService(
    CatalogDbContext catalog, UserManager<CatalogUser> users, AccountProvisioner provisioner,
    EnrollmentCode codes, EnrollmentDelivery delivery, TimeProvider clock, ILogger<EnrollmentService> logger)
{
    internal static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromDays(1);
    private const int MaximumAttempts = 5;
    private const int MaximumResends = 3;
    private const int MaximumRequestsPerHour = 3;

    public async Task<Guid> RequestAsync(string name, string email, string password, Guid? requestId, CancellationToken ct)
    {
        var enrollmentId = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var normalized = users.NormalizeEmail(email)!;
        var subject = new CatalogUser { UserName = email, Email = email, DisplayName = name };
        var passwordHash = users.PasswordHasher.HashPassword(subject, password);

        await using var transaction = await catalog.Database.BeginTransactionAsync(ct);
        await LockEmailAsync(normalized, ct);
        if (requestId is not null)
        {
            var prior = await catalog.Enrollments.AsNoTracking()
                .SingleOrDefaultAsync(row => row.NormalizedEmail == normalized && row.RequestId == requestId, ct);
            if (prior is not null)
                return prior.Id;
        }

        var cutoff = now.AddHours(-1);
        if (await catalog.Enrollments.CountAsync(row => row.NormalizedEmail == normalized && row.CreatedAtUtc >= cutoff, ct)
            >= MaximumRequestsPerHour)
            return enrollmentId;

        var enrollment = new CatalogEnrollment
        {
            Id = enrollmentId, RequestId = requestId, CreatedAtUtc = now,
            Email = email, NormalizedEmail = normalized, DisplayName = name, PasswordHash = passwordHash,
        };
        var code = IssueCode(enrollment, now);
        catalog.Enrollments.Add(enrollment);
        await catalog.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await DeliverAsync(enrollment, code, ct);
        return enrollmentId;
    }

    public async Task ResendAsync(Guid enrollmentId, CancellationToken ct)
    {
        await using var transaction = await catalog.Database.BeginTransactionAsync(ct);
        var enrollment = await LockEnrollmentAsync(enrollmentId, ct);
        var now = clock.GetUtcNow();
        if (enrollment is null || enrollment.CodeConsumedAtUtc is not null ||
            enrollment.Resends >= MaximumResends || enrollment.FailedAttempts >= MaximumAttempts ||
            enrollment.CreatedAtUtc.Add(EnrollmentLifetime) <= now ||
            enrollment.CodeIssuedAtUtc.AddMinutes(1) > now)
            return;

        var code = IssueCode(enrollment, now);
        enrollment.Resends++;
        await catalog.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await DeliverAsync(enrollment, code, ct);
    }

    public async Task<bool> ConfirmAsync(Guid enrollmentId, string code, CancellationToken ct)
    {
        try
        {
            await using var transaction = await catalog.Database.BeginTransactionAsync(ct);
            var enrollment = await LockEnrollmentAsync(enrollmentId, ct);
            var now = clock.GetUtcNow();
            if (enrollment is not { CodeDigest: { } digest, PasswordHash: { } passwordHash } ||
                enrollment.CodeConsumedAtUtc is not null || enrollment.CodeExpiresAtUtc <= now ||
                enrollment.CreatedAtUtc.Add(EnrollmentLifetime) <= now || enrollment.FailedAttempts >= MaximumAttempts)
                return false;

            if (!codes.Verify(enrollment.Id, digest, code))
            {
                enrollment.FailedAttempts++;
                await catalog.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return false;
            }

            await LockEmailAsync(enrollment.NormalizedEmail, ct);
            enrollment.CodeConsumedAtUtc = now;
            enrollment.CodeDigest = null;
            enrollment.PasswordHash = null;
            var normalizedLogin = users.NormalizeName(enrollment.Email);
            if (await catalog.Users.AnyAsync(row => row.NormalizedUserName == normalizedLogin ||
                row.NormalizedEmail == enrollment.NormalizedEmail, ct))
            {
                await catalog.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return false;
            }

            var subject = new CatalogUser
            {
                Id = Guid.NewGuid(), UserName = enrollment.Email, Email = enrollment.Email,
                DisplayName = enrollment.DisplayName, IsActive = true, EmailConfirmed = true, PasswordHash = passwordHash,
                SecurityStamp = Guid.NewGuid().ToString("N"),
            };
            // Identity owns normalization and validation. The verifier was created at submission.
            if (!(await users.CreateAsync(subject)).Succeeded)
                return false;
            var account = new CatalogAccount { Id = Guid.NewGuid(), SubjectId = subject.Id, Confirmed = true };
            var binding = provisioner.CreateBinding(account.Id, Guid.NewGuid());
            catalog.Accounts.Add(account);
            catalog.Bindings.Add(binding);
            enrollment.AccountId = account.Id;
            enrollment.BindingId = binding.Id;
            enrollment.ProvisioningStage = "reserved";
            enrollment.RetryAtUtc = now;
            await catalog.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UserNameIndex" })
        {
            // A different identity writer can reserve the same login outside the enrollment workflow.
            return false;
        }
    }

    public async Task<string> StateAsync(Guid enrollmentId, CancellationToken ct)
    {
        var state = await (from enrollment in catalog.Enrollments.AsNoTracking()
                           join account in catalog.Accounts on enrollment.AccountId equals account.Id
                           join binding in catalog.Bindings on enrollment.BindingId equals binding.Id
                           where enrollment.Id == enrollmentId && binding.AccountId == account.Id && account.Confirmed
                           select new { account.State, binding.Published, binding.Ready, binding.InMaintenance })
            .SingleOrDefaultAsync(ct);
        if (state is null)
            return "pending";
        return state is { State: CatalogAccountState.Active, Published: true, Ready: true, InMaintenance: false }
            ? "active" : "provisioning";
    }

    private Task LockEmailAsync(string normalizedEmail, CancellationToken ct) =>
        catalog.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedEmail}, 58201))", ct);

    private async Task<CatalogEnrollment?> LockEnrollmentAsync(Guid id, CancellationToken ct)
    {
        var rows = await catalog.Enrollments.FromSqlInterpolated(
            $"""SELECT * FROM "CatalogEnrollments" WHERE "Id" = {id} FOR UPDATE""").ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    private string IssueCode(CatalogEnrollment enrollment, DateTimeOffset now)
    {
        string code;
        do { code = EnrollmentCode.Create(); }
        while (enrollment.CodeDigest is { } previous && codes.Verify(enrollment.Id, previous, code));
        enrollment.CodeDigest = codes.Digest(enrollment.Id, code);
        enrollment.CodeIssuedAtUtc = now;
        enrollment.CodeExpiresAtUtc = now.AddMinutes(10);
        return code;
    }

    private async Task DeliverAsync(CatalogEnrollment enrollment, string code, CancellationToken ct)
    {
        try
        {
            await delivery.SendAsync(enrollment.Id, enrollment.Email, code, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Enrollment {EnrollmentId} code delivery failed. A resend can issue a new code.",
                enrollment.Id);
        }
    }
}
