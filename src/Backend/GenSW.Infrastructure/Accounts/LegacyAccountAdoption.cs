using GenSW.Application.Accounts;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GenSW.Infrastructure.Accounts;

public sealed record LegacyReservation(Guid AccountId, Guid BindingId, string DatabaseName, Guid VolumeId);

// The operator restores and migrates the reserved resources independently. Neither
// reservation nor verification makes the account reachable through ERP authentication.
public sealed class LegacyAccountAdoption(
    CatalogDbContext catalog, CatalogBindings bindings, AccountProvisioner provisioner,
    AccountLifecycle lifecycle, UserManager<CatalogUser> users, IConfiguration configuration)
{
    public Task<LegacyReservation> ReserveAsync(Guid accountId, string userName, string displayName,
        Guid erpActorId, CancellationToken ct) =>
        AccountScope.TranslateAsync(async () =>
        {
            userName = userName.Trim();
            displayName = displayName.Trim();
            if (accountId == Guid.Empty || erpActorId == Guid.Empty || userName.Length is < 1 or > 256 ||
                displayName.Length is < 1 or > 200)
                throw new AccountUnavailableException();

            await VerifyCatalogAsync(ct);
            CatalogBinding binding;
            await using (var transaction = await catalog.Database.BeginTransactionAsync(ct))
            {
                var account = await catalog.Accounts.SingleOrDefaultAsync(row => row.Id == accountId, ct);
                var user = await users.FindByNameAsync(userName);
                if (account is null)
                {
                    if (user is not null)
                        throw new AccountUnavailableException();

                    user = new CatalogUser
                    {
                        Id = Guid.NewGuid(),
                        IsActive = true,
                        DisplayName = displayName,
                        UserName = userName,
                    };
                    if (!(await users.CreateAsync(user)).Succeeded)
                        throw new AccountUnavailableException();

                    account = new CatalogAccount
                    {
                        Id = accountId, SubjectId = user.Id, Confirmed = true, LicenseCohort = LicenseCohort.Compatibility,
                    };
                    binding = provisioner.CreateBinding(account.Id, erpActorId);
                    catalog.Accounts.Add(account);
                    catalog.Bindings.Add(binding);
                    await catalog.SaveChangesAsync(ct);
                }
                else
                {
                    if (user is null || !user.IsActive || user.Id != account.SubjectId ||
                        user.DisplayName != displayName || user.PasswordHash is not null)
                        throw new AccountUnavailableException();

                    binding = await FindReservationAsync(accountId, bindingId: null, ct);
                    if (binding.ErpActorId != erpActorId || binding.Ready)
                        throw new AccountUnavailableException();
                }

                await transaction.CommitAsync(ct);
            }

            await provisioner.ReserveLegacyResourcesAsync(accountId, binding.Id, ct);
            return new LegacyReservation(accountId, binding.Id, binding.DatabaseName, binding.VolumeId);
        });

    public Task VerifyAsync(Guid accountId, Guid bindingId, CancellationToken ct) =>
        AccountScope.TranslateAsync(async () =>
        {
            await VerifyCatalogAsync(ct);
            await FindReservationAsync(accountId, bindingId, ct);
            await provisioner.VerifyLegacyResourcesAsync(accountId, bindingId, ct);
            return true;
        });

    public Task PublishAsync(Guid accountId, Guid bindingId, string password, CancellationToken ct) =>
        AccountScope.TranslateAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length is < 15 or > 1024)
                throw new AccountUnavailableException();

            await VerifyCatalogAsync(ct);
            var binding = await FindReservationAsync(accountId, bindingId, ct);
            if (!binding.Ready || binding.VerifiedMigration != binding.ExpectedMigration)
                throw new AccountUnavailableException();

            // Recheck the restored resources before assigning an initial credential.
            await provisioner.VerifyLegacyResourcesAsync(accountId, bindingId, ct);
            await using (var transaction = await catalog.Database.BeginTransactionAsync(bindings.TransactionIsolation, ct))
            {
                var subjectId = await catalog.Accounts.Where(row => row.Id == accountId)
                    .Select(row => row.SubjectId).SingleAsync(ct);
                if (!await bindings.LockSubjectAsync(subjectId, ct))
                    throw new AccountUnavailableException();

                await FindReservationAsync(accountId, bindingId, ct);
                var user = await catalog.Users.SingleAsync(row => row.Id == subjectId, ct);
                await catalog.Entry(user).ReloadAsync(ct);
                if (!user.IsActive)
                    throw new AccountUnavailableException();

                user.AccessFailedCount = 0;
                user.LockoutEnd = null;
                var credentialAccepted = user.PasswordHash is null
                    ? (await users.AddPasswordAsync(user, password)).Succeeded
                    : await users.CheckPasswordAsync(user, password) && (await users.UpdateAsync(user)).Succeeded;
                if (!credentialAccepted)
                    throw new AccountUnavailableException();

                await transaction.CommitAsync(ct);
            }

            await lifecycle.ActivateAsync(accountId, bindingId, binding.Revision, generation: 1, ct);
            return true;
        });

    private async Task<CatalogBinding> FindReservationAsync(Guid accountId, Guid? bindingId, CancellationToken ct)
    {
        if (accountId == Guid.Empty || bindingId == Guid.Empty)
            throw new AccountUnavailableException();

        var reservation = await (from account in catalog.Accounts.AsNoTracking()
                                 join user in catalog.Users.AsNoTracking() on account.SubjectId equals user.Id
                                 join binding in catalog.Bindings.AsNoTracking() on account.Id equals binding.AccountId
                                 where account.Id == accountId && account.State == CatalogAccountState.Pending &&
                                       account.Confirmed && account.AccessGeneration == 1 && user.IsActive &&
                                       !binding.Published && !binding.InMaintenance && binding.Revision == 1
                                 select new { Binding = binding, SubjectId = user.Id }).SingleOrDefaultAsync(ct);
        if (reservation is null || (bindingId.HasValue && reservation.Binding.Id != bindingId) ||
            await catalog.Enrollments.AnyAsync(row => row.AccountId == accountId ||
                                                    row.BindingId == reservation.Binding.Id, ct) ||
            await catalog.UserRoles.AnyAsync(row => row.UserId == reservation.SubjectId, ct))
            throw new AccountUnavailableException();

        return reservation.Binding;
    }

    private async Task VerifyCatalogAsync(CancellationToken ct)
    {
        var cluster = configuration["LegacyAdoption:CatalogCluster"];
        var database = configuration["LegacyAdoption:CatalogDatabase"];
        if (string.IsNullOrWhiteSpace(cluster) || string.IsNullOrWhiteSpace(database) ||
            catalog.Database.GetDbConnection() is not NpgsqlConnection connection ||
            connection.Database != database)
            throw new AccountUnavailableException();

        await catalog.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT current_database() = @database AND current_setting('cluster_name') = @cluster";
            command.Parameters.AddWithValue("database", database);
            command.Parameters.AddWithValue("cluster", cluster);
            if (await command.ExecuteScalarAsync(ct) is not true ||
                !catalog.Database.GetMigrations().SequenceEqual(await catalog.Database.GetAppliedMigrationsAsync(ct)))
                throw new AccountUnavailableException();
        }
        finally
        {
            await catalog.Database.CloseConnectionAsync();
        }
    }
}
