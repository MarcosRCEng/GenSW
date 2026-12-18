using GenSW.Infrastructure.Authentication;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GenSW.Infrastructure.Identity;

/// <summary>One administrative command per scope. Never registered by the HTTP application.</summary>
public sealed class PlatformAdministration(
    CatalogDbContext catalog, UserManager<CatalogUser> users,
    RoleManager<IdentityRole<Guid>> roles, TimeProvider clock)
{
    private const string Manager = PlatformAuthentication.ManageAccountsRole;

    public async Task<string> ApplyAsync(
        AuthorizedPlatformChange approval, string? password, CancellationToken ct = default)
    {
        var change = approval.Change;
        if (!catalog.Database.IsNpgsql() || !ValidWindow(change))
            return "Rejected";

        await using var tx = await catalog.Database.BeginTransactionAsync(ct);
        var matches = await catalog.Database.SqlQuery<bool>(
            $"SELECT current_database() = {change.Database} AND current_setting('cluster_name') = {change.Cluster} AS \"Value\"")
            .SingleAsync(ct);
        if (!matches || string.IsNullOrWhiteSpace(change.Cluster) ||
            !(await catalog.Database.GetAppliedMigrationsAsync(ct)).SequenceEqual(catalog.Database.GetMigrations()))
            return "Rejected";

        // Serialize approvals even before the singleton exists. Login and refresh acquire
        // these same subject locks, so their sessions cannot escape the revocation below.
        await catalog.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(611, 1)", ct);
        var bindings = new CatalogBindings(catalog);
        foreach (var id in new[] { change.SubjectId, change.PreviousSubjectId, change.ExpectedMarker }
                     .OfType<Guid>().Distinct().Order())
            await bindings.LockSubjectAsync(id, ct);
        if (!ValidWindow(change))
            return "Rejected";

        var prior = await catalog.PlatformAudits.AsNoTracking()
            .Where(row => row.RequestId == change.RequestId).ToArrayAsync(ct);
        if (prior.Length > 0)
            return prior.All(row => row.RequestHash == approval.Hash && row.Result is "Applied" or "Unchanged")
                ? "Replay" : "Rejected";

        var marker = await catalog.InitialOperators.SingleOrDefaultAsync(ct);
        var version = await catalog.PlatformAudits.LongCountAsync(row => row.Result == "Applied", ct);
        var target = await catalog.Users.SingleOrDefaultAsync(row => row.Id == change.SubjectId, ct);
        var previous = change.PreviousSubjectId is Guid oldId
            ? await catalog.Users.SingleOrDefaultAsync(row => row.Id == oldId, ct) : null;
        var before = await ReadRolesAsync(target);
        var outgoing = await ReadRolesAsync(previous);
        var result = "Rejected";
        if (version == change.ExpectedVersion && marker?.SubjectId == change.ExpectedMarker &&
            before.SetEquals(change.ExpectedRoles) && outgoing.SetEquals(change.PreviousRoles) &&
            await CanApplyAsync(change, marker, target, previous, before, outgoing))
        {
            // A rejected Identity operation may already have saved changes. Roll those
            // back before recording the refusal, keeping the outer transaction locked.
            await tx.CreateSavepointAsync("before_identity", ct);
            try
            {
                result = await ChangeRolesAsync(change, marker, target, previous, before, outgoing, password, ct);
            }
            catch (IdentityRefusal)
            {
                await tx.RollbackToSavepointAsync("before_identity", ct);
                catalog.ChangeTracker.Clear();
            }
        }

        var now = clock.GetUtcNow();
        if (!ValidWindow(change))
            return "Rejected";
        Record(change.SubjectId, before, change.Roles);
        if (change.PreviousSubjectId is Guid replacedId)
            Record(replacedId, outgoing, []);
        await catalog.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;

        void Record(Guid subject, IEnumerable<string> from, IEnumerable<string> to)
        {
            catalog.PlatformAudits.Add(new CatalogPlatformAudit
            {
                Id = Guid.NewGuid(), RequestId = change.RequestId, RequestHash = approval.Hash,
                ApproverId = change.ApproverId, ExecutorId = change.ExecutorId,
                SubjectId = subject, Action = change.Action, OccurredAtUtc = now, Result = result,
                BeforeRoles = string.Join(',', from.Order(StringComparer.Ordinal)),
                AfterRoles = string.Join(',', (result == "Rejected" ? from : to).Order(StringComparer.Ordinal)),
            });
        }
    }

    public bool ValidWindow(PlatformChange change)
    {
        var now = clock.GetUtcNow();
        return change.IssuedAtUtc <= now && now < change.ExpiresAtUtc &&
               change.ExpiresAtUtc - change.IssuedAtUtc <= TimeSpan.FromMinutes(15);
    }

    private async Task<HashSet<string>> ReadRolesAsync(CatalogUser? user) =>
        user is null ? [] : (await users.GetRolesAsync(user))
            .Intersect(PlatformAuthentication.Roles, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);

    private async Task<bool> CanApplyAsync(PlatformChange change, CatalogInitialOperator? marker,
        CatalogUser? target, CatalogUser? previous, HashSet<string> before, HashSet<string> outgoing)
    {
        var requested = change.Roles;
        var wantsRead = requested.Contains(Manager);
        if (change.SubjectId == change.PreviousSubjectId ||
            (change.PreviousSubjectId.HasValue && previous is null) ||
            (change.Action is "replace" or "recover") != change.PreviousSubjectId.HasValue ||
            (requested.Any(role => role is PlatformAuthentication.LicenseGrantRole
                or PlatformAuthentication.LicenseRevokeRole) && !wantsRead))
            return false;

        if (change.Create)
        {
            if (target is not null || requested.Length == 0 || await users.FindByNameAsync(change.UserName) is not null)
                return false;
        }
        else if (target is null || target.UserName != change.UserName ||
                 (requested.Except(before).Any() && !target.IsActive))
            return false;

        return change.Action switch
        {
            "initial" => marker is null && before.Count == 0 && wantsRead && requested.Length == 1 &&
                         !await (from membership in catalog.UserRoles
                                 join role in catalog.Roles on membership.RoleId equals role.Id
                                 where role.Name == Manager select membership).AnyAsync(),
            // Never silently nominate a different custodian when retiring the current one.
            "set" => marker is not null && (marker.SubjectId != change.SubjectId || wantsRead) &&
                     await HasCurrentManagerAsync(marker.SubjectId),
            "replace" => previous is not null && marker?.SubjectId == previous.Id && wantsRead &&
                         await HasCurrentManagerAsync(previous.Id),
            // A legacy catalog can have an approved manager but no singleton. Only
            // an explicit handover of that manager can establish the missing marker.
            "recover" => previous is not null && wantsRead &&
                         (marker is null ? outgoing.Contains(Manager) : marker.SubjectId == previous.Id),
            _ => false,
        };
    }

    private async Task<bool> HasCurrentManagerAsync(Guid subjectId)
    {
        var user = await users.FindByIdAsync(subjectId.ToString("D"));
        return user is { IsActive: true } && !string.IsNullOrWhiteSpace(user.PasswordHash) &&
               !await users.IsLockedOutAsync(user) && (await ReadRolesAsync(user)).Contains(Manager);
    }

    private async Task<string> ChangeRolesAsync(PlatformChange change, CatalogInitialOperator? marker,
        CatalogUser? target, CatalogUser? previous, HashSet<string> before, HashSet<string> outgoing,
        string? password, CancellationToken ct)
    {
        if (target is null)
        {
            if (string.IsNullOrWhiteSpace(password))
                throw new IdentityRefusal();
            target = new CatalogUser
            {
                Id = change.SubjectId, UserName = change.UserName, IsActive = true,
                DisplayName = "Operador de plataforma", LockoutEnabled = true,
            };
            Require(await users.CreateAsync(target, password));
        }
        else if (change.Action != "set" || change.Roles.Except(before).Any())
        {
            if (!target.IsActive || string.IsNullOrWhiteSpace(password) ||
                await users.IsLockedOutAsync(target) || !await users.CheckPasswordAsync(target, password))
                throw new IdentityRefusal();
        }

        if (change.Action == "set" && before.SetEquals(change.Roles))
            return "Unchanged";

        foreach (var name in change.Roles)
        {
            var role = await roles.FindByNameAsync(name);
            if (role is null)
                Require(await roles.CreateAsync(new IdentityRole<Guid>(name) { Id = Guid.NewGuid() }));
            else if (role.Name != name)
                throw new IdentityRefusal();
        }

        await SetAsync(target, before, change.Roles, ct);
        if (previous is not null)
            await SetAsync(previous, outgoing, [], ct);

        if (marker is null)
            catalog.InitialOperators.Add(new CatalogInitialOperator
                { Id = 1, SubjectId = target.Id, GrantedAtUtc = clock.GetUtcNow() });
        else if (previous is not null)
        {
            marker.SubjectId = target.Id;
            marker.GrantedAtUtc = clock.GetUtcNow();
        }
        return "Applied";
    }

    private async Task SetAsync(CatalogUser user, HashSet<string> before, string[] after, CancellationToken ct)
    {
        var remove = before.Except(after).ToArray();
        var add = after.Except(before).ToArray();
        if (remove.Length != 0)
            Require(await users.RemoveFromRolesAsync(user, remove));
        if (add.Length != 0)
            Require(await users.AddToRolesAsync(user, add));
        if (!(await ReadRolesAsync(user)).SetEquals(after))
            throw new IdentityRefusal();

        var now = clock.GetUtcNow();
        await catalog.Sessions.Where(row => row.SubjectId == user.Id &&
                row.Audience == CatalogSessionAudience.Platform && row.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAtUtc, now), ct);
    }

    private sealed class IdentityRefusal : Exception { }

    private static void Require(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new IdentityRefusal();
    }
}
