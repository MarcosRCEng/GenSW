using GenSW.Application.Accounts;
using GenSW.Domain.People;
using GenSW.Infrastructure.Catalog;
using GenSW.Infrastructure.Identity;
using GenSW.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GenSW.Infrastructure.Accounts;

public sealed class AccountProvisioner(
    CatalogDbContext catalog, CatalogBindings bindings, AccountResources resources,
    AccountLifecycle lifecycle, IAccountDestinationVerifier destination, TimeProvider clock)
{
    private const string ErpAdminRole = "Admin";

    private enum ProvisioningStep { Enrollment, ReserveLegacy, VerifyLegacy }

    public CatalogBinding CreateBinding(Guid accountId, Guid actorId)
    {
        var id = Guid.NewGuid();
        var reference = ProvisionedAccountResources.Reference(id);
        return new CatalogBinding
        {
            Id = id,
            AccountId = accountId,
            ErpActorId = actorId,
            Revision = 1,
            DatabaseId = Guid.NewGuid(),
            DatabaseName = reference,
            DatabaseSecretRef = reference,
            MaintenanceSecretRef = reference,
            VolumeId = Guid.NewGuid(),
            VolumeRef = reference,
            ExpectedMigration = resources.Provisioned.MigrationTarget,
        };
    }

    public Task ProvisionAsync(Guid accountId, Guid bindingId,
        Func<string, CancellationToken, Task> recordStage, CancellationToken ct) =>
        PrepareAsync(accountId, bindingId, ProvisioningStep.Enrollment, recordStage, ct);

    internal Task ReserveLegacyResourcesAsync(Guid accountId, Guid bindingId, CancellationToken ct) =>
        PrepareAsync(accountId, bindingId, ProvisioningStep.ReserveLegacy, NoStage, ct);

    internal Task VerifyLegacyResourcesAsync(Guid accountId, Guid bindingId, CancellationToken ct) =>
        PrepareAsync(accountId, bindingId, ProvisioningStep.VerifyLegacy, NoStage, ct);

    private static Task NoStage(string _, CancellationToken __) => Task.CompletedTask;

    private async Task PrepareAsync(Guid accountId, Guid bindingId, ProvisioningStep step,
        Func<string, CancellationToken, Task> recordStage, CancellationToken ct)
    {
        var reservation = await (from candidate in catalog.Accounts.AsNoTracking()
                                 join principal in catalog.Users.AsNoTracking() on candidate.SubjectId equals principal.Id
                                 join target in catalog.Bindings.AsNoTracking() on candidate.Id equals target.AccountId
                                 where candidate.Id == accountId && target.Id == bindingId && candidate.Confirmed && principal.IsActive
                                 select new { Account = candidate, Binding = target, principal.DisplayName }).SingleOrDefaultAsync(ct)
            ?? throw new AccountUnavailableException();
        var account = reservation.Account;
        var binding = reservation.Binding;
        var enrollment = step == ProvisioningStep.Enrollment;
        if (enrollment && binding.Published && binding.Ready)
            return; // A retry following successful publication never reprovisions or reactivates it.

        var managed = resources.Provisioned;
        var reference = ProvisionedAccountResources.Reference(binding.Id);
        var cluster = managed.ExpectedCluster;
        if (account.State != CatalogAccountState.Pending || account.AccessGeneration != 1 || binding.Revision != 1 ||
            binding.Published || binding.InMaintenance ||
            (step == ProvisioningStep.ReserveLegacy && binding.Ready) || binding.DatabaseName != reference ||
            binding.DatabaseSecretRef != reference || binding.MaintenanceSecretRef != reference || binding.VolumeRef != reference ||
            binding.ExpectedMigration != managed.MigrationTarget ||
            await catalog.Bindings.AnyAsync(other => other.Id != binding.Id && other.DatabaseName == reference, ct))
            throw new AccountUnavailableException();

        var root = managed.Volume(reference);
        var otherVolumes = await catalog.Bindings.AsNoTracking().Where(other => other.Id != binding.Id)
            .Select(other => other.VolumeRef).ToListAsync(ct);
        foreach (var other in otherVolumes)
        {
            var configured = resources.ConfiguredVolume(other);
            if (!string.IsNullOrWhiteSpace(configured) &&
                PrivateVolume.Overlaps(root, PrivateVolume.CanonicalPath(configured)))
                throw new AccountUnavailableException();
        }

        var administration = managed.AdministrationConnection();
        await using (var review = new GenSWDbContext(new DbContextOptionsBuilder<GenSWDbContext>()
            .UseNpgsql(administration.ConnectionString).Options))
        {
            if (review.Database.GetMigrations().LastOrDefault() != binding.ExpectedMigration ||
                !ErpSchemaMaintenance.Fingerprint(ErpSchemaMaintenance.CreateReviewSql(review, "0", binding.ExpectedMigration))
                    .Equals(managed.MigrationSqlSha256, StringComparison.OrdinalIgnoreCase))
                throw new AccountUnavailableException();
        }

        await recordStage("reserve-database", ct);
        await using var server = new NpgsqlConnection(administration.ConnectionString);
        await server.OpenAsync(ct);
        await VerifyAdministrationAsync(server, cluster, administration, ct);
        // Cluster-local lock serializes resource creation across service replicas.
        if (await ScalarAsync(server, "SELECT pg_try_advisory_lock(hashtextextended(@ref, 582))", ct,
            ("ref", reference)) is not true)
            throw new AccountUnavailableException();
        if (step != ProvisioningStep.VerifyLegacy)
            await PrepareDatabaseAsync(server, binding, reference, ct);
        if (step == ProvisioningStep.ReserveLegacy)
        {
            managed.PrepareVolume(reference, binding.VolumeId);
            return;
        }

        await recordStage("migrate-erp", ct);
        var owner = ProvisionedAccountResources.RoleName(reference, ProvisionedRole.Migrator);
        await using var migration = new NpgsqlConnection(managed.Connection(reference, reference, ProvisionedRole.Migrator));
        await migration.OpenAsync(ct);
        await VerifyDatabaseAsync(migration, cluster, binding, owner, ct);
        await using var db = new GenSWDbContext(new DbContextOptionsBuilder<GenSWDbContext>().UseNpgsql(migration).Options);
        if (enrollment)
            await MigrateEnrollmentAsync(db, migration, binding, ct);
        await PostgreSqlAccountDestination.VerifyHistoryAsync(db, binding.ExpectedMigration, ct);

        if (!enrollment)
            await VerifyLegacyImagesAsync(db, root, binding.VolumeId, ct);
        await recordStage("prepare-erp-actor", ct);
        await PrepareErpAsync(db, migration, account, binding, reservation.DisplayName, reference, enrollment, ct);
        await recordStage("prepare-private-volume", ct);
        if (enrollment)
            managed.PrepareVolume(reference, binding.VolumeId);

        await recordStage("verify-destination", ct);
        await VerifyFenceAsync(managed, reference, ct);
        var verified = await destination.VerifyAsync(account, binding, ct);
        if (!verified.Roles.SequenceEqual([ErpAdminRole]) || verified.ActorName != reservation.DisplayName.Trim())
            throw new AccountUnavailableException();

        if (enrollment)
            await recordStage("publish", ct);
        await using (var transaction = await catalog.Database.BeginTransactionAsync(ct))
        {
            await bindings.LockAccountAsync(accountId, ct);
            if (!await catalog.Accounts.AnyAsync(other => other.Id == accountId && other.Confirmed &&
                other.State == CatalogAccountState.Pending && other.AccessGeneration == account.AccessGeneration, ct) ||
                await catalog.Bindings.Where(row => row.Id == binding.Id && row.Revision == binding.Revision &&
                        !row.Published && !row.InMaintenance)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.Ready, true)
                        .SetProperty(row => row.VerifiedMigration, binding.ExpectedMigration), ct) != 1)
                throw new AccountUnavailableException();
            if (catalog.Bindings.Local.SingleOrDefault(row => row.Id == binding.Id) is { } tracked)
                await catalog.Entry(tracked).ReloadAsync(ct);
            await transaction.CommitAsync(ct);
        }

        if (enrollment)
            await lifecycle.ActivateAsync(accountId, binding.Id, binding.Revision, account.AccessGeneration, ct);
    }

    private static async Task MigrateEnrollmentAsync(
        GenSWDbContext db, NpgsqlConnection migration, CatalogBinding binding, CancellationToken ct)
    {
        var known = db.Database.GetMigrations().ToArray();
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        if (!known.Take(applied.Length).SequenceEqual(applied) ||
            (applied.Length == 0 && await ScalarAsync(migration, """
                SELECT EXISTS (
                    SELECT FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_%'
                      AND NOT (n.nspname = 'public' AND c.relname IN ('__EFMigrationsHistory', 'PK___EFMigrationsHistory'))
                )
                """, ct) is not false))
            throw new AccountUnavailableException();
        await db.GetService<IMigrator>().MigrateAsync(binding.ExpectedMigration, ct);
    }

    private static async Task VerifyLegacyImagesAsync(
        GenSWDbContext db, string root, Guid volumeId, CancellationToken ct)
    {
        using var marker = PrivateVolume.Hold(root, volumeId, FileShare.Read);
        var keys = await db.ImagensAnimal.Select(row => row.ArquivoKey)
            .Union(db.ImagensAnimal.Select(row => row.MiniaturaKey))
            .Union(db.ImagensVariedade.Select(row => row.ArquivoKey))
            .Union(db.ImagensVariedade.Select(row => row.MiniaturaKey))
            .ToListAsync(ct);
        byte[] pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
        var signature = new byte[pngSignature.Length];
        foreach (var key in keys)
        {
            if (key.Length != 36 || !key.EndsWith(".png", StringComparison.Ordinal) ||
                !Guid.TryParseExact(key[..32], "N", out _))
                throw new AccountUnavailableException();

            var file = new FileInfo(Path.Combine(root, key));
            if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new AccountUnavailableException();

            await using var content = file.OpenRead();
            await content.ReadExactlyAsync(signature, ct);
            if (!signature.AsSpan().SequenceEqual(pngSignature))
                throw new AccountUnavailableException();
        }
    }

    private static async Task VerifyAdministrationAsync(NpgsqlConnection connection, string cluster,
        NpgsqlConnectionStringBuilder expected, CancellationToken ct)
    {
        if (await ScalarAsync(connection, """
            SELECT current_database() = @database AND current_setting('cluster_name') = @cluster
               AND session_user = @username AND current_user = session_user
               AND current_setting('server_version_num')::integer >= 160000
               AND EXISTS (SELECT FROM pg_roles WHERE rolname = session_user AND rolcreatedb AND rolcreaterole
                           AND NOT (rolsuper OR rolreplication OR rolbypassrls))
            """, ct, ("database", expected.Database!), ("cluster", cluster), ("username", expected.Username!)) is not true)
            throw new AccountUnavailableException();
    }

    private async Task PrepareDatabaseAsync(NpgsqlConnection server, CatalogBinding binding, string reference, CancellationToken ct)
    {
        var managed = resources.Provisioned;
        var owner = ProvisionedAccountResources.RoleName(reference, ProvisionedRole.Migrator);
        var marker = DatabaseMarker(binding);
        var exists = await ScalarAsync(server, """
            SELECT pg_get_userbyid(datdba) = @owner AND NOT datistemplate AND
                   (shobj_description(oid, 'pg_database') = @marker OR
                      (shobj_description(oid, 'pg_database') IS NULL AND NOT datallowconn))
            FROM pg_database WHERE datname = @name
            """, ct, ("owner", owner), ("marker", marker), ("name", reference));
        if (exists is not null and not true || await ScalarAsync(server, """
            SELECT EXISTS (SELECT FROM pg_database WHERE datname <> @name AND pg_get_userbyid(datdba) = @owner)
            """, ct, ("name", reference), ("owner", owner)) is not false)
            throw new AccountUnavailableException();

        await using (var transaction = await server.BeginTransactionAsync(ct))
        {
            foreach (var role in Enum.GetValues<ProvisionedRole>())
            {
                var roleName = ProvisionedAccountResources.RoleName(reference, role);
                var roleMarker = $"gensw:582:{binding.DatabaseId:D}:{role}";
                var valid = await ScalarAsync(server, """
                    SELECT rolcanlogin AND NOT (rolsuper OR rolinherit OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
                       AND shobj_description(oid, 'pg_authid') IS NOT DISTINCT FROM @marker
                       AND NOT EXISTS (SELECT FROM pg_auth_members WHERE member = r.oid)
                    FROM pg_roles r WHERE rolname = @role
                    """, ct, ("role", roleName), ("marker", roleMarker));
                if (valid is not null and not true || (exists is true && valid is null))
                    throw new AccountUnavailableException();
                managed.PreparePassword(reference, role, valid is true);
                if (valid is null)
                    await CreateRoleAsync(server, roleName, roleMarker, managed.ReadPassword(reference, role), ct);
            }
            await ExecuteAsync(server, $"GRANT {owner} TO CURRENT_USER WITH INHERIT FALSE, SET TRUE", ct);
            await transaction.CommitAsync(ct);
        }

        if (exists is null)
            await ExecuteAsync(server, $"CREATE DATABASE {reference} WITH OWNER {owner} TEMPLATE template0 ALLOW_CONNECTIONS false", ct);

        await using var setup = await server.BeginTransactionAsync(ct);
        // All identifiers here come from the validated binding GUID, never a request.
        await ExecuteAsync(server, $"""
            SET LOCAL ROLE {owner};
            REVOKE ALL ON DATABASE {reference} FROM PUBLIC;
            COMMENT ON DATABASE {reference} IS '{marker}';
            ALTER DATABASE {reference} WITH ALLOW_CONNECTIONS true;
            """, ct);
        await setup.CommitAsync(ct);
    }

    private static async Task CreateRoleAsync(NpgsqlConnection server, string role, string marker, string password, CancellationToken ct)
    {
        // PostgreSQL utility statements do not accept bind placeholders. The secret
        // is sent as a bind parameter and only interpolated by the server locally.
        await ExecuteAsync(server, """
            SELECT set_config('gensw.provision_role', @role, true),
                   set_config('gensw.provision_marker', @marker, true),
                   set_config('gensw.provision_password', @password, true)
            """, ct, ("role", role), ("marker", marker), ("password", password));
        await ExecuteAsync(server, """
            SET LOCAL password_encryption = 'scram-sha-256';
            DO $setup$
            BEGIN
                EXECUTE format('CREATE ROLE %I LOGIN NOINHERIT PASSWORD %L',
                    current_setting('gensw.provision_role'), current_setting('gensw.provision_password'));
                EXECUTE format('COMMENT ON ROLE %I IS %L',
                    current_setting('gensw.provision_role'), current_setting('gensw.provision_marker'));
            EXCEPTION WHEN OTHERS THEN
                RAISE EXCEPTION USING MESSAGE = 'Provisioned role setup failed', ERRCODE = SQLSTATE;
            END
            $setup$;
            SELECT set_config('gensw.provision_password', '', true);
            """, ct);
    }

    private static async Task VerifyDatabaseAsync(NpgsqlConnection connection, string cluster, CatalogBinding binding,
        string owner, CancellationToken ct)
    {
        if (await ScalarAsync(connection, """
            SELECT current_database() = @name AND current_setting('cluster_name') = @cluster
              AND current_user = session_user AND session_user = @owner
              AND EXISTS (SELECT FROM pg_catalog.pg_database WHERE datname = @name AND pg_get_userbyid(datdba) = @owner
                          AND shobj_description(oid, 'pg_database') = @marker AND NOT datistemplate)
            """, ct, ("name", binding.DatabaseName), ("owner", owner), ("cluster", cluster), ("marker", DatabaseMarker(binding))) is not true)
            throw new AccountUnavailableException();
    }

    private async Task PrepareErpAsync(GenSWDbContext db, NpgsqlConnection connection, CatalogAccount account,
        CatalogBinding binding, string name, string reference, bool seedActor, CancellationToken ct)
    {
        var runtime = ProvisionedAccountResources.RoleName(reference, ProvisionedRole.Runtime);
        var fence = ProvisionedAccountResources.RoleName(reference, ProvisionedRole.Fence);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ExecuteAsync(connection, $"""
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public, gensw_scope TO {runtime};
            GRANT USAGE ON SCHEMA gensw_scope TO {fence};
            GRANT SELECT ON public."__EFMigrationsHistory", public."AspNetUsers",
                public."AspNetRoles", public."AspNetUserRoles" TO {runtime};
            GRANT USAGE ON SEQUENCE public."AnimalCodigoInternoSequence" TO {runtime};
            GRANT EXECUTE ON FUNCTION gensw_scope.identity(), gensw_scope.verify_generation() TO {runtime};
            GRANT EXECUTE ON FUNCTION gensw_scope.advance_fence(uuid, uuid, uuid, bigint, bigint, boolean) TO {fence};
            """, ct);
        var businessTables = db.Model.GetEntityTypes().Select(entity => entity.GetTableName())
            .OfType<string>().Where(table => !table.StartsWith("AspNet", StringComparison.Ordinal) && table != "RefreshSessions")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(table => $"public.\"{table.Replace("\"", "\"\"")}\"");
        await ExecuteAsync(connection, $"GRANT SELECT, INSERT, UPDATE, DELETE ON {string.Join(", ", businessTables)} TO {runtime}", ct);

        // A committed seed is reused. We refuse an incompatible projection or marker.
        var actor = await db.Users.Include(row => row.Pessoa).SingleOrDefaultAsync(row => row.Id == binding.ErpActorId, ct);
        var role = await db.Roles.SingleOrDefaultAsync(row => row.NormalizedName == "ADMIN", ct);
        if (seedActor && actor is null && role is null)
        {
            var now = clock.GetUtcNow();
            var person = Pessoa.Criar(TipoPessoa.Fisica, name, null, now);
            actor = new ApplicationUser
            {
                Id = binding.ErpActorId, PessoaId = person.Id, Pessoa = person, IsActive = true,
                CreatedAtUtc = now, UpdatedAtUtc = now,
            };
            role = new IdentityRole<Guid>(ErpAdminRole) { Id = Guid.NewGuid(), NormalizedName = "ADMIN" };
            db.Pessoas.Add(person);
            db.Users.Add(actor);
            db.Roles.Add(role);
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = actor.Id, RoleId = role.Id });
            await db.SaveChangesAsync(ct);
        }
        else if (actor is not { IsActive: true, Pessoa.Ativo: true } || actor.Pessoa.Nome != name.Trim() ||
            role?.Name != ErpAdminRole || !await db.UserRoles.AnyAsync(row => row.UserId == actor.Id && row.RoleId == role.Id, ct))
            throw new AccountUnavailableException();

        await ExecuteAsync(connection, """
            INSERT INTO gensw_scope.destination (database_id, account_id, binding_id, binding_revision, generation, enabled)
            VALUES (@database, @account, @binding, @revision, @generation, true)
            ON CONFLICT (singleton) DO NOTHING
            """, ct, ("database", binding.DatabaseId), ("account", account.Id), ("binding", binding.Id),
            ("revision", binding.Revision), ("generation", account.AccessGeneration));
        if (await ScalarAsync(connection, """
            SELECT database_id = @database AND account_id = @account AND binding_id = @binding
               AND binding_revision = @revision AND generation = @generation AND enabled FROM gensw_scope.destination
            """, ct, ("database", binding.DatabaseId), ("account", account.Id), ("binding", binding.Id),
            ("revision", binding.Revision), ("generation", account.AccessGeneration)) is not true)
            throw new AccountUnavailableException();
        await ExecuteAsync(connection, $"GRANT CONNECT ON DATABASE {reference} TO {runtime}, {fence}", ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task VerifyFenceAsync(ProvisionedAccountResources managed, string reference, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(managed.Connection(reference, reference, ProvisionedRole.Fence));
        await connection.OpenAsync(ct);
        if (await ScalarAsync(connection, """
            SELECT current_database() = @database AND current_user = @role AND session_user = @role
                AND has_function_privilege(session_user, 'gensw_scope.advance_fence(uuid, uuid, uuid, bigint, bigint, boolean)', 'EXECUTE')
                AND NOT has_function_privilege(session_user, 'gensw_scope.identity()', 'EXECUTE')
                AND NOT has_schema_privilege(session_user, 'public', 'CREATE')
                AND NOT has_database_privilege(session_user, current_database(), 'CREATE')
                AND NOT has_table_privilege(session_user, 'public."Pessoas"', 'SELECT')
                AND NOT EXISTS (SELECT FROM pg_database d WHERE d.datname <> current_database() AND d.datallowconn
                                AND has_database_privilege(session_user, d.oid, 'CONNECT'))
            """, ct, ("database", reference), ("role", ProvisionedAccountResources.RoleName(reference, ProvisionedRole.Fence))) is not true)
            throw new AccountUnavailableException();
    }

    private static string DatabaseMarker(CatalogBinding binding) => $"gensw:582:{binding.DatabaseId:D}:{binding.AccountId:D}:{binding.Id:D}";

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql, CancellationToken ct,
        params (string Name, object Value)[] values)
    {
        await using var command = Command(connection, sql, values);
        return await command.ExecuteScalarAsync(ct);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct,
        params (string Name, object Value)[] values)
    {
        await using var command = Command(connection, sql, values);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, (string Name, object Value)[] values)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);
        return command;
    }
}
