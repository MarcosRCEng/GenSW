using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GenSW.API.Authentication;
using GenSW.Infrastructure.Accounts;
using GenSW.Infrastructure.Catalog;
using GenSW.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace GenSW.API.Tests;

public sealed partial class AccountEnrollmentApiTests
{
    private const string Enrollment = "/api/v1/enrollment";
    private const string Login = "/api/v1/auth/login";
    private const string Origin = "https://localhost:5173";
    private const string Cluster = "gensw_582_synthetic";
    private const string Migration = "20261128120100_AccountJobEnvelope";
    private const string CatalogRuntime = "gensw_582_catalog_runtime";
    private const string Provisioner = "gensw_582_provisioner";
    private const string SyntheticPassword = AuthWebApplicationFactory.ValidPassword;

    [Fact]
    public async Task Codes_are_bound_and_single_use_and_partial_provisioning_resumes_the_same_reservation()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        using var paths = new TestPaths();
        var settings = await PrepareClusterAsync(server, paths);
        var clock = new AdjustableClock();
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock)));
        });
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
        });
        const string email = "integration-a@example.test";
        var invitations = app.Services.GetRequiredService<EnrollmentInvitation>();
        var invitation = invitations.Issue(email, DateTimeOffset.UtcNow.AddHours(1));
        var expired = invitations.Issue(email, DateTimeOffset.UtcNow.AddMinutes(-1));
        using var invitationResponse = await client.PostAsJsonAsync($"{Enrollment}/invitation", new { invitation });
        Assert.Equal(HttpStatusCode.OK, invitationResponse.StatusCode);
        Assert.Equal(email, (await invitationResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
        await AssertStatusAsync(client.PostAsJsonAsync(Enrollment,
            new { name = "Sintético", email, password = SyntheticPassword }), HttpStatusCode.BadRequest);
        await AssertStatusAsync(client.PostAsJsonAsync(Enrollment,
            new { name = "Sintético", email, password = SyntheticPassword, invitation = "inválido" }), HttpStatusCode.Forbidden);
        await AssertStatusAsync(client.PostAsJsonAsync(Enrollment,
            new { name = "Sintético", email, password = SyntheticPassword, invitation = expired }), HttpStatusCode.Forbidden);
        await AssertStatusAsync(client.PostAsJsonAsync(Enrollment,
            new { name = "Sintético", email = "outro@example.test", password = SyntheticPassword, invitation }), HttpStatusCode.Forbidden);
        Assert.Empty(Directory.GetFiles(paths.Pickup));
        await using var catalog = Central(server.ConnectionString);
        Assert.Empty(await catalog.Enrollments.AsNoTracking().ToListAsync());
        var key = Guid.NewGuid();
        var duplicate = await Task.WhenAll(RequestAsync(client, email, invitation, key), RequestAsync(client, email, invitation, key));
        var id = duplicate[0];
        Assert.Equal(id, duplicate[1]);
        var firstCode = Assert.Single(Pickup(paths, id));
        Assert.Equal("pending", await StatusAsync(client, id));
        Assert.Equal("pending", await StatusAsync(client, Guid.NewGuid()));
        await AssertStatusAsync(client.PostAsJsonAsync(Enrollment,
            new { name = "Sintético", email, password = SyntheticPassword, invitation, databaseName = "cliente" }),
            HttpStatusCode.BadRequest);
        await AssertStatusAsync(SignInAsync(client, email), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(client.PostAsJsonAsync($"{Enrollment}/{id}/confirm", new { }), HttpStatusCode.BadRequest);
        await AssertStatusAsync(ConfirmAsync(client, id, firstCode == "999999" ? "000000" : "999999"),
            HttpStatusCode.BadRequest);
        await AssertStatusAsync(ConfirmAsync(client, Guid.NewGuid(), firstCode), HttpStatusCode.BadRequest);

        clock.Advance(TimeSpan.FromMinutes(11));
        await AssertStatusAsync(ConfirmAsync(client, id, firstCode), HttpStatusCode.BadRequest);
        var resends = await Task.WhenAll(client.PostAsync($"{Enrollment}/{id}/resend", null),
            client.PostAsync($"{Enrollment}/{id}/resend", null));
        Assert.All(resends, response => { Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); response.Dispose(); });
        var secondCode = Assert.Single(Pickup(paths, id), code => code != firstCode);
        await AssertStatusAsync(ConfirmAsync(client, id, firstCode), HttpStatusCode.BadRequest);
        var confirmations = await Task.WhenAll(ConfirmAsync(client, id, secondCode), ConfirmAsync(client, id, secondCode));
        Assert.Equal(new[] { HttpStatusCode.Accepted, HttpStatusCode.BadRequest },
            confirmations.Select(response => response.StatusCode).Order().ToArray());
        foreach (var response in confirmations)
            response.Dispose();
        await AssertStatusAsync(ConfirmAsync(client, id, secondCode), HttpStatusCode.BadRequest);

        await WaitForAsync(async () => (await EnrollmentRecordAsync(server, id)).ProvisioningStage == "retry:prepare-private-volume");
        var partial = await EnrollmentRecordAsync(server, id);
        Assert.Equal(1, partial.ProvisioningAttempts);
        Assert.NotNull(partial.CodeConsumedAtUtc);
        Assert.Null(partial.CodeDigest);
        Assert.Null(partial.PasswordHash);
        var reserved = await catalog.Bindings.AsNoTracking().SingleAsync(row => row.Id == partial.BindingId);
        Assert.False(reserved.Published);
        await VerifyHistoryAsync(server, reserved);
        Assert.Equal("provisioning", await StatusAsync(client, id));
        await AssertStatusAsync(SignInAsync(client, email), HttpStatusCode.Unauthorized);
        Directory.CreateDirectory(paths.VolumeGate);
        clock.Advance(TimeSpan.FromSeconds(6));
        await WaitForAsync(async () => await StatusAsync(client, id) == "active");
        var complete = await EnrollmentRecordAsync(server, id);
        Assert.Equal(partial.AccountId, complete.AccountId);
        Assert.Equal(partial.BindingId, complete.BindingId);
        Assert.Equal(2, complete.ProvisioningAttempts);
        Assert.Equal(reserved.VolumeId.ToString("D"),
            File.ReadAllText(Path.Combine(paths.VolumeGate, reserved.VolumeRef, PrivateVolume.MarkerName)));

        using var signIn = await SignInAsync(client, email);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var access = await signIn.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            access.GetProperty("accessToken").GetString());
        await AssertStatusAsync(client.GetAsync("/api/v1/auth/me"), HttpStatusCode.OK);
        await AssertStatusAsync(client.PostAsync($"/api/v1/platform/accounts/{complete.AccountId}/deactivate", null),
            HttpStatusCode.Unauthorized);
        await AssertStatusAsync(client.PostAsync($"/api/v1/platform/accounts/{complete.AccountId}/password-reset", null),
            HttpStatusCode.Unauthorized);

        var duplicateEmail = await RequestAsync(client, email, invitation, Guid.NewGuid());
        Assert.NotEqual(id, duplicateEmail);
        var latest = Assert.Single(Pickup(paths, duplicateEmail));
        await AssertStatusAsync(ConfirmAsync(client, duplicateEmail, latest), HttpStatusCode.BadRequest);
        Assert.Equal("pending", await StatusAsync(client, duplicateEmail));
        Assert.Equal(1, await catalog.Accounts.CountAsync());
    }

    [Fact]
    public async Task Legacy_reservation_stays_closed_until_explicit_publication_and_preserves_the_actor()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        using var paths = new TestPaths();
        Directory.CreateDirectory(paths.VolumeGate);
        var settings = await PrepareClusterAsync(server, paths);
        settings["LegacyAdoption:CatalogCluster"] = Cluster;
        settings["LegacyAdoption:CatalogDatabase"] =
            new NpgsqlConnectionStringBuilder(settings["ConnectionStrings:GenSWCatalog"]).Database!;
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureServices(services => services.AddScoped<LegacyAccountAdoption>());
        });
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
        });

        const string userName = "legacy-synthetic";
        const string displayName = "Titular histórico sintético";
        var accountId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        using var scope = app.Services.CreateScope();
        var adoption = scope.ServiceProvider.GetRequiredService<LegacyAccountAdoption>();
        var reservation = await adoption.ReserveAsync(accountId, userName, displayName, actorId, default);
        Assert.Equal(reservation, await adoption.ReserveAsync(accountId, userName, displayName, actorId, default));
        await Assert.ThrowsAsync<GenSW.Application.Accounts.AccountUnavailableException>(() =>
            adoption.ReserveAsync(Guid.NewGuid(), userName, displayName, actorId, default));
        await AssertStatusAsync(SignInAsync(client, userName), HttpStatusCode.Unauthorized);

        var connection = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = reservation.DatabaseName };
        await using var erp = Erp(connection.ConnectionString);
        await erp.Database.OpenConnectionAsync();
        await erp.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('role', {reservation.DatabaseName + "_owner"}, false)");
        Assert.Empty(await erp.Database.GetAppliedMigrationsAsync());
        await Assert.ThrowsAsync<GenSW.Application.Accounts.AccountUnavailableException>(() =>
            adoption.VerifyAsync(accountId, reservation.BindingId, default));

        const string previousMigration = "20261112205407_AddFormulationOptimization";
        await erp.GetService<IMigrator>().MigrateAsync(previousMigration);
        var now = DateTimeOffset.UtcNow;
        var person = GenSW.Domain.People.Pessoa.Criar(GenSW.Domain.People.TipoPessoa.Fisica, displayName, null, now);
        var actor = new GenSW.Infrastructure.Identity.ApplicationUser
        {
            Id = actorId, Pessoa = person, PessoaId = person.Id, IsActive = true,
            PasswordHash = "verificador-antigo-sintetico", CreatedAtUtc = now, UpdatedAtUtc = now,
        };
        var role = new Microsoft.AspNetCore.Identity.IdentityRole<Guid>("Admin")
            { Id = Guid.NewGuid(), NormalizedName = "ADMIN" };
        var species = GenSW.Domain.Species.Especie.Criar("Espécie sintética", null, now);
        var variety = GenSW.Domain.Varieties.Variedade.Criar(species.Id, "Variedade sintética", now);
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2El0AAAAASUVORK5CYII=");
        var original = $"{Guid.NewGuid():N}.png";
        var thumbnail = $"{Guid.NewGuid():N}.png";
        var image = GenSW.Domain.Varieties.ImagemVariedade.Criar(variety.Id, original, thumbnail, png.Length, 1, 1,
            0, "Cópia sintética", null, now);
        erp.AddRange(person, actor, role, species, variety, image,
            new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = actorId, RoleId = role.Id });
        await erp.SaveChangesAsync();
        await Assert.ThrowsAsync<GenSW.Application.Accounts.AccountUnavailableException>(() =>
            adoption.VerifyAsync(accountId, reservation.BindingId, default));
        Assert.DoesNotContain(Migration, await erp.Database.GetAppliedMigrationsAsync());

        // The operator applies the reviewed range to the restored database before verification.
        var range = ErpSchemaMaintenance.CreateReviewSql(erp, previousMigration, Migration);
        await erp.Database.ExecuteSqlRawAsync(range);
        var volume = Path.Combine(paths.VolumeGate, reservation.DatabaseName);
        await File.WriteAllBytesAsync(Path.Combine(volume, original), png);
        await Assert.ThrowsAsync<GenSW.Application.Accounts.AccountUnavailableException>(() =>
            adoption.VerifyAsync(accountId, reservation.BindingId, default));
        await File.WriteAllBytesAsync(Path.Combine(volume, thumbnail), png);

        await adoption.VerifyAsync(accountId, reservation.BindingId, default);
        await using var catalog = Central(server.ConnectionString);
        var closed = await catalog.Bindings.AsNoTracking().SingleAsync(row => row.Id == reservation.BindingId);
        Assert.True(closed.Ready);
        Assert.False(closed.Published);
        Assert.Equal(CatalogAccountState.Pending, (await catalog.Accounts.AsNoTracking().SingleAsync()).State);
        await AssertStatusAsync(SignInAsync(client, userName), HttpStatusCode.Unauthorized);
        await adoption.PublishAsync(accountId, reservation.BindingId, SyntheticPassword, default);

        using var signIn = await SignInAsync(client, userName);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var token = await signIn.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            token.GetProperty("accessToken").GetString());
        var route = $"/api/v1/variedades/{variety.Id:D}/imagens/{image.Id:D}/conteudo";
        foreach (var version in new[] { "visualizacao", "miniatura" })
        {
            using var response = await client.GetAsync($"{route}?versao={version}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(png, await response.Content.ReadAsByteArrayAsync());
        }

        erp.ChangeTracker.Clear();
        var restoredActor = await erp.Users.AsNoTracking().SingleAsync();
        Assert.Equal(actorId, restoredActor.Id);
        Assert.Equal(person.Id, restoredActor.PessoaId);
        Assert.Null(restoredActor.PasswordHash);
        Assert.Equal(role.Id, (await erp.UserRoles.AsNoTracking().SingleAsync()).RoleId);
    }

    [Fact]
    public async Task Browser_harness_verifies_two_published_synthetic_destinations()
    {
        var manifest = Environment.GetEnvironmentVariable("GENSW_582_BROWSER_MANIFEST");
        var apiDll = Environment.GetEnvironmentVariable("GENSW_582_BROWSER_API_DLL");
        if (manifest is null || apiDll is null)
            return; // Deliberate opt-in for external Playwright orchestration, as in the #581 harness.

        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        using var paths = new TestPaths();
        var settings = await PrepareClusterAsync(server, paths);
        var keyRing = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(paths.Secrets)!, "browser-key-ring"));
        var protection = DataProtectionProvider.Create(keyRing, builder => builder.SetApplicationName("GenSW"));
        var invitations = new EnrollmentInvitation(protection);
        var expiration = DateTimeOffset.UtcNow.AddMinutes(15);
        var invitationPaths = new[] { "browser-a@example.test", "browser-b@example.test" }.ToDictionary(
            email => email, email => $"/cadastro#convite={invitations.Issue(email, expiration)}");
        settings["DataProtection:KeyRingDirectory"] = keyRing.FullName;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var apiUrl = $"https://localhost:{port}";
        var start = new ProcessStartInfo("dotnet") { CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add(apiDll);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add(apiUrl);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        foreach (var (key, value) in settings)
            start.Environment[key.Replace(":", "__")] = value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Synthetic API failed to start.");
        try
        {
            using var client = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
            });
            await WaitForAsync(async () =>
            {
                try { return (await client.GetAsync(apiUrl + "/api/v1/ready")).IsSuccessStatusCode; }
                catch (HttpRequestException) { return false; }
            });
            await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
            {
                apiUrl, pickupDirectory = paths.Pickup, volumeGatePath = paths.VolumeGate, invitationPaths,
            }));
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7));
            while (!File.Exists(manifest + ".done"))
                await Task.Delay(150, deadline.Token);

            await using var catalog = Central(server.ConnectionString);
            var rows = await (from enrollment in catalog.Enrollments
                              join account in catalog.Accounts on enrollment.AccountId equals account.Id
                              join binding in catalog.Bindings on enrollment.BindingId equals binding.Id
                              where enrollment.Email == "browser-a@example.test" || enrollment.Email == "browser-b@example.test"
                              select new { enrollment, account, binding }).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(2, rows.Select(row => row.binding.DatabaseId).Distinct().Count());
            Assert.Equal(2, rows.Select(row => row.binding.DatabaseName).Distinct().Count());
            Assert.Equal(2, rows.Select(row => row.binding.VolumeId).Distinct().Count());
            Assert.Equal(2, rows.Select(row => row.binding.VolumeRef).Distinct().Count());
            foreach (var row in rows)
            {
                Assert.True(row.account.Confirmed);
                Assert.Equal(CatalogAccountState.Active, row.account.State);
                Assert.True(row.binding.Published);
                Assert.True(row.binding.Ready);
                Assert.NotNull(row.enrollment.CodeConsumedAtUtc);
                Assert.Null(row.enrollment.CodeDigest);
                await VerifyHistoryAsync(server, row.binding);
                Assert.Equal(row.binding.VolumeId.ToString("D"),
                    File.ReadAllText(Path.Combine(paths.VolumeGate, row.binding.VolumeRef, PrivateVolume.MarkerName)));
                await using var runtime = new NpgsqlConnection(Connection(server, row.binding.DatabaseName, "gensw_test"));
                await runtime.OpenAsync();
                await using var isolation = new NpgsqlCommand("""
                    SELECT NOT EXISTS (SELECT FROM pg_database WHERE datallowconn AND datname <> current_database()
                        AND has_database_privilege(@role, datname, 'CONNECT'))
                       AND NOT has_schema_privilege(@role, 'public', 'CREATE')
                       AND NOT has_database_privilege(@role, current_database(), 'CREATE')
                    """, runtime);
                isolation.Parameters.AddWithValue("role", row.binding.DatabaseName + "_rt");
                Assert.True((bool)(await isolation.ExecuteScalarAsync())!);
                await using var unauthenticated = new NpgsqlConnection(Connection(server, row.binding.DatabaseName,
                    row.binding.DatabaseName + "_rt"));
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => unauthenticated.OpenAsync());
            }
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            File.Delete(manifest);
            File.Delete(manifest + ".done");
        }
    }

    private static async Task<Dictionary<string, string>> PrepareClusterAsync(EphemeralPostgreSql server, TestPaths paths)
    {
        await using var catalog = Central(server.ConnectionString);
        var catalogName = new NpgsqlConnectionStringBuilder(server.ConnectionString).Database!;
        await using var connection = new NpgsqlConnection(server.ConnectionString);
        await connection.OpenAsync();
        await using (var verify = new NpgsqlCommand("""
            SELECT current_database() = @db AND current_setting('cluster_name') = @cluster
               AND session_user = 'gensw_test'
               AND to_regclass('public."__EFMigrationsHistory"') IS NULL
               AND NOT EXISTS (SELECT FROM pg_tables WHERE schemaname = 'public')
            """, connection))
        {
            verify.Parameters.AddWithValue("db", catalogName);
            verify.Parameters.AddWithValue("cluster", Cluster);
            Assert.True((bool)(await verify.ExecuteScalarAsync())!);
        }
        Assert.Empty(await catalog.Database.GetAppliedMigrationsAsync());
        var catalogSql = catalog.GetService<IMigrator>().GenerateScript("0", null, MigrationsSqlGenerationOptions.Idempotent);
        var catalogHash = Fingerprint(catalogSql);
        if (Environment.GetEnvironmentVariable("GENSW_582_CATALOG_SQL_SHA256") is { } reviewedCatalog)
            Assert.Equal(reviewedCatalog, catalogHash, ignoreCase: true);
        await catalog.Database.MigrateAsync();
        Assert.Equal(catalog.Database.GetMigrations(), await catalog.Database.GetAppliedMigrationsAsync());

        await using var erpReview = Erp(server.ConnectionString);
        var erpHash = ErpSchemaMaintenance.Fingerprint(ErpSchemaMaintenance.CreateReviewSql(erpReview, "0", Migration));
        if (Environment.GetEnvironmentVariable("GENSW_582_ERP_SQL_SHA256") is { } reviewedErp)
            Assert.Equal(reviewedErp, erpHash, ignoreCase: true);
        await using var bootstrap = new NpgsqlCommand($"""
            REVOKE CONNECT ON DATABASE postgres, template1, {catalogName} FROM PUBLIC;
            CREATE ROLE {CatalogRuntime} LOGIN NOINHERIT;
            CREATE ROLE {Provisioner} LOGIN CREATEDB CREATEROLE NOINHERIT;
            GRANT CONNECT ON DATABASE postgres TO {Provisioner};
            GRANT CONNECT ON DATABASE {catalogName} TO {CatalogRuntime};
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public TO {CatalogRuntime};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {CatalogRuntime};
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {CatalogRuntime};
            """, connection);
        await bootstrap.ExecuteNonQueryAsync();
        await server.RequirePasswordForProvisionedRolesAsync();
        return new Dictionary<string, string>
        {
            ["ConnectionStrings:GenSWCatalog"] = Connection(server, catalogName, CatalogRuntime),
            ["Authentication:Jwt:Issuer"] = AuthWebApplicationFactory.JwtIssuer,
            ["Authentication:Jwt:Audience"] = AuthWebApplicationFactory.JwtAudience,
            ["Authentication:Jwt:SigningKey"] = AuthWebApplicationFactory.JwtSigningKey,
            ["Cors:AllowedOrigins:0"] = Origin,
            ["Enrollment:Enabled"] = "true",
            ["Enrollment:CodeKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Enrollment:Delivery:Mode"] = "SyntheticPickup",
            ["Enrollment:Delivery:PickupDirectory"] = paths.Pickup,
            ["EnrollmentProvisioning:ProvisionerConnection"] = Connection(server, "postgres", Provisioner),
            ["EnrollmentProvisioning:ExpectedClusterName"] = Cluster,
            ["EnrollmentProvisioning:MigrationTarget"] = Migration,
            ["EnrollmentProvisioning:MigrationSqlSha256"] = erpHash,
            ["EnrollmentProvisioning:SecretRoot"] = paths.Secrets,
            ["EnrollmentProvisioning:VolumeRoot"] = paths.VolumeGate,
        };
    }

    private static async Task VerifyHistoryAsync(EphemeralPostgreSql server, CatalogBinding binding)
    {
        var superuser = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = binding.DatabaseName };
        await using var erp = Erp(superuser.ConnectionString);
        var applied = (await erp.Database.GetAppliedMigrationsAsync()).ToArray();
        Assert.Equal(Migration, applied[^1]);
        Assert.Equal(erp.Database.GetMigrations().ToArray(), applied);
    }

    private static async Task<CatalogEnrollment> EnrollmentRecordAsync(EphemeralPostgreSql server, Guid id)
    {
        await using var catalog = Central(server.ConnectionString);
        return await catalog.Enrollments.AsNoTracking().SingleAsync(row => row.Id == id);
    }

    private static async Task<Guid> RequestAsync(HttpClient client, string email, string invitation, Guid key)
    {
        using var response = await client.PostAsJsonAsync(Enrollment,
            new { name = "Titular sintético", email, password = SyntheticPassword, invitation, requestId = key });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enrollmentId").GetGuid();
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid id, string code) =>
        client.PostAsJsonAsync($"{Enrollment}/{id}/confirm", new { code });

    private static async Task<string?> StatusAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<JsonElement>($"{Enrollment}/{id}")).GetProperty("state").GetString();

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string email) =>
        client.PostAsJsonAsync(Login, new { userName = email, password = SyntheticPassword });

    private static async Task AssertStatusAsync(Task<HttpResponseMessage> pending, HttpStatusCode status)
    {
        using var response = await pending;
        Assert.Equal(status, response.StatusCode);
    }

    private static async Task WaitForAsync(Func<Task<bool>> predicate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        while (!await predicate())
            await Task.Delay(150, deadline.Token);
    }

    private static string[] Pickup(TestPaths paths, Guid enrollmentId) =>
        Directory.EnumerateFiles(paths.Pickup, "*.json").Select(File.ReadAllText)
            .Select(content => JsonSerializer.Deserialize<JsonElement>(content))
            .Where(row => row.GetProperty("enrollmentId").GetGuid() == enrollmentId)
            .Select(row => row.GetProperty("code").GetString()!).ToArray();

    private static string Connection(EphemeralPostgreSql server, string database, string user) =>
        new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = database, Username = user }.ConnectionString;

    private static GenSWDbContext Erp(string connection) => new(new DbContextOptionsBuilder<GenSWDbContext>().UseNpgsql(connection).Options);
    private static CatalogDbContext Central(string connection) => new(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(connection).Options);
    private static string Fingerprint(string sql) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql.ReplaceLineEndings("\n"))));

    private sealed class AdjustableClock : TimeProvider
    {
        private long offset;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref offset));
        public void Advance(TimeSpan duration) => Interlocked.Add(ref offset, duration.Ticks);
    }

    private sealed class TestPaths : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("gensw-582-enrollment-");
        public string Pickup => Path.Combine(directory.FullName, "mail");
        public string Secrets => Path.Combine(directory.FullName, "secrets");
        public string VolumeGate => Path.Combine(directory.FullName, "volumes");

        public TestPaths()
        {
            foreach (var path in new[] { Secrets, Pickup })
            {
                if (OperatingSystem.IsWindows())
                    Directory.CreateDirectory(path);
                else
                    Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
