using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GenSW.Infrastructure.Catalog;
using GenSW.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static GenSW.Infrastructure.Authentication.PlatformAuthentication;

namespace GenSW.API.Tests;

[Collection(PostgreSqlAuthCollection.Name)]
public sealed class PlatformAdministrationTests : IDisposable
{
    private const string Cluster = "gensw_platform_test";
    private const string Catalog = "gensw_catalog_tests";
    private const string Auth = "/api/v1/platform/auth";
    private const string Secret = AuthWebApplicationFactory.ValidPassword;
    private readonly RSA approver = RSA.Create(2048);
    private readonly RSA executor = RSA.Create(2048);
    private readonly Guid approverId = Guid.NewGuid();
    private readonly Guid executorId = Guid.NewGuid();

    [Fact]
    public async Task Populated_catalog_supports_transfer_recovery_and_fresh_login_without_changing_erp()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        await using var factory = new AuthWebApplicationFactory(server.ConnectionString);
        await factory.InitializeAsync();
        var mixed = await factory.SeedUserAsync("test_owner", roles: ["Admin"]);
        var first = Initial();
        var account = await factory.ExecuteCatalogAsync(db => db.Accounts.SingleAsync());
        var path = $"/api/v1/platform/accounts/{account.Id}/license";
        using var erp = factory.CreateHttpsClient(true);
        using var erpLogin = await erp.LoginAsync(mixed.UserName, mixed.Password);
        erp.DefaultRequestHeaders.Authorization = new("Bearer", (await erpLogin.ReadAccessTokenAsync()).AccessToken);
        var original = await erp.GetStringAsync("/api/v1/auth/license");
        Assert.Equal("Applied", await Apply(factory, first));
        Assert.Equal(1, await factory.ExecuteCatalogAsync(db => db.Accounts.CountAsync()));
        using var initialSession = await Login(factory, first.UserName);
        Assert.Equal(HttpStatusCode.OK, (await initialSession.GetAsync(path)).StatusCode);

        var transfer = first with
        {
            RequestId = Guid.NewGuid(), ExpectedMarker = first.SubjectId, ExpectedVersion = 1,
            Action = "replace", SubjectId = mixed.SubjectId, UserName = mixed.UserName, Create = false,
            PreviousSubjectId = first.SubjectId, PreviousRoles = [ManageAccountsRole],
        };
        Assert.Equal("Rejected", await Apply(factory, transfer, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.OK, (await initialSession.GetAsync(path)).StatusCode);
        transfer = transfer with { RequestId = Guid.NewGuid() };
        Assert.Equal("Applied", await Apply(factory, transfer));
        await AssertClosed(initialSession, path);
        using var one = await Login(factory, mixed.UserName);
        using var two = await Login(factory, mixed.UserName);
        Assert.Equal(HttpStatusCode.OK, (await one.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await two.GetAsync(path)).StatusCode);

        var recovery = transfer with
        {
            RequestId = Guid.NewGuid(), ExpectedMarker = mixed.SubjectId, ExpectedVersion = 3,
            Action = "recover", SubjectId = Guid.NewGuid(), UserName = "test_replacement", Create = true,
            PreviousSubjectId = mixed.SubjectId,
        };
        var refresh = two.PostAsync(Auth + "/refresh", null);
        Assert.Equal("Applied", await Apply(factory, recovery));
        using var rotated = await refresh;
        Assert.Contains(rotated.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
        if (rotated.IsSuccessStatusCode)
            two.DefaultRequestHeaders.Authorization = new("Bearer", (await rotated.ReadAccessTokenAsync()).AccessToken);

        // A later regrant must not resurrect either session, even if a refresh won the lock.
        var grant = transfer with
        {
            RequestId = Guid.NewGuid(), Action = "set", ExpectedMarker = recovery.SubjectId,
            ExpectedVersion = 5, PreviousSubjectId = null, PreviousRoles = [],
        };
        Assert.Equal("Applied", await Apply(factory, grant));
        await AssertClosed(one, path);
        await AssertClosed(two, path);
        using var fresh = await Login(factory, mixed.UserName);
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync(path)).StatusCode);
        var withdrawal = grant with
        {
            RequestId = Guid.NewGuid(), ExpectedVersion = 6, ExpectedRoles = [ManageAccountsRole], Roles = [],
        };
        Assert.Equal("Applied", await Apply(factory, withdrawal, null));
        await AssertClosed(fresh, path);
        using var successor = await Login(factory, recovery.UserName);
        Assert.Equal(HttpStatusCode.OK, (await successor.GetAsync(path)).StatusCode);
        Assert.Equal(original, await erp.GetStringAsync("/api/v1/auth/license"));
        Assert.Equal(HttpStatusCode.OK, (await erp.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsync("/api/v1/auth/refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await erp.GetAsync("/api/v1/pessoas")).StatusCode);

        await factory.ExecuteCatalogAsync(async db =>
        {
            Assert.Empty(await db.LicenseAudits.ToListAsync());
            Assert.Equal(recovery.SubjectId, (await db.InitialOperators.SingleAsync()).SubjectId);
            Assert.Equal(account.AccessGeneration, (await db.Accounts.SingleAsync()).AccessGeneration);
            var rows = await db.PlatformAudits.ToArrayAsync();
            Assert.Equal(7, rows.Count(row => row.Result == "Applied"));
            Assert.Equal(2, rows.Count(row => row.Result == "Rejected"));
            Assert.All(rows, row =>
            {
                Assert.Equal(approverId, row.ApproverId);
                Assert.Equal(executorId, row.ExecutorId);
                Assert.NotEqual(default, row.OccurredAtUtc);
                Assert.Equal(64, row.RequestHash.Length);
            });
            var old = rows.Single(row => row.RequestId == recovery.RequestId && row.SubjectId == mixed.SubjectId);
            Assert.Equal(ManageAccountsRole, old.BeforeRoles);
            Assert.Empty(old.AfterRoles);
            var active = rows.Single(row => row.RequestId == recovery.RequestId && row.SubjectId == recovery.SubjectId);
            Assert.Empty(active.BeforeRoles);
            Assert.Equal(ManageAccountsRole, active.AfterRoles);
            return true;
        });
    }

    [Fact]
    public async Task Only_reviewed_current_state_can_change_and_concurrent_decisions_are_serialized()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        await using var factory = new AuthWebApplicationFactory(server.ConnectionString);
        await factory.InitializeAsync();
        var first = Initial();
        Assert.Equal("Rejected", await Apply(factory, first with { Cluster = "elsewhere" }));
        Assert.Equal("Rejected", await Apply(factory, first with { Database = "elsewhere" }));
        Assert.Equal("Rejected", await Apply(factory, first with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) }));
        Assert.Equal("Rejected", await Apply(factory, first with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1) }));
        Assert.Empty(await factory.ExecuteCatalogAsync(db => db.PlatformAudits.ToArrayAsync()));

        Assert.Equal("Rejected", await Apply(factory, first with { RequestId = Guid.NewGuid(), Roles = [ManageAccountsRole, LicenseGrantRole] }));
        Assert.Equal("Rejected", await Apply(factory, first with { RequestId = Guid.NewGuid() }, "short"));
        Assert.Empty(await factory.ExecuteCatalogAsync(db => db.Users.ToArrayAsync()));
        Assert.Empty(await factory.ExecuteCatalogAsync(db => db.InitialOperators.ToArrayAsync()));

        var applied = await Task.WhenAll(Apply(factory, first), Apply(factory, first));
        Assert.Equal(["Applied", "Replay"], applied.Order().ToArray());
        Assert.Equal("Rejected", await Apply(factory, first with { UserName = "changed" }));
        Assert.Equal("Rejected", await Apply(factory, Initial() with { ExpectedVersion = 1, ExpectedMarker = first.SubjectId }));
        var edit = first with
        {
            Action = "set", ExpectedVersion = 1, ExpectedMarker = first.SubjectId,
            Create = false, ExpectedRoles = [ManageAccountsRole], RequestId = Guid.NewGuid(),
        };
        Assert.Equal("Unchanged", await Apply(factory, edit, null));
        Assert.Equal("Rejected", await Apply(factory, edit with { RequestId = Guid.NewGuid(), Roles = [] }, null));
        Assert.Equal("Rejected", await Apply(factory, edit with { RequestId = Guid.NewGuid(), ExpectedRoles = [] }));
        Assert.Equal("Rejected", await Apply(factory, edit with { RequestId = Guid.NewGuid(), ExpectedMarker = null }));
        Assert.Equal("Rejected", await Apply(factory, edit with { RequestId = Guid.NewGuid(), UserName = "other" }));

        var a = edit with { RequestId = Guid.NewGuid(), Roles = [ManageAccountsRole, LicenseGrantRole] };
        var b = edit with { RequestId = Guid.NewGuid(), Roles = [ManageAccountsRole, LicenseRevokeRole] };
        var result = await Task.WhenAll(Apply(factory, a), Apply(factory, b));
        Assert.Equal(["Applied", "Rejected"], result.Order().ToArray());
        var granted = result[0] == "Applied" ? a : b;
        var rollback = edit with { RequestId = Guid.NewGuid(), ExpectedVersion = 2, ExpectedRoles = granted.Roles };
        Assert.Equal("Applied", await Apply(factory, rollback, null));
        Assert.Equal("Rejected", await Apply(factory, granted with { RequestId = Guid.NewGuid() }));
        Assert.Equal("Replay", await Apply(factory, granted));
        Assert.Equal(1, await factory.ExecuteCatalogAsync(db => db.UserRoles.CountAsync()));
    }

    [Fact]
    public async Task Orphaned_marker_requires_independent_recovery_and_an_audit_failure_rolls_back_the_transfer()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        await using var factory = new AuthWebApplicationFactory(server.ConnectionString);
        await factory.InitializeAsync();
        var owner = await factory.SeedUserAsync("test_legacy");
        var first = Initial() with { SubjectId = owner.SubjectId, UserName = owner.UserName, Create = false };
        Assert.Equal("Applied", await Apply(factory, first));
        var next = Initial() with
        {
            ExpectedMarker = first.SubjectId, ExpectedVersion = 1, Action = "replace",
            PreviousSubjectId = first.SubjectId, PreviousRoles = [ManageAccountsRole],
        };
        using var session = await Login(factory, owner.UserName);
        await Assert.ThrowsAsync<SimulatedAuditFailure>(() => Apply(factory, next, failAudit: true));
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync(Auth + "/me")).StatusCode);
        Assert.Equal(1, await factory.ExecuteCatalogAsync(db => db.Users.CountAsync()));
        Assert.Equal(first.SubjectId, await factory.ExecuteCatalogAsync(db => db.InitialOperators.Select(x => x.SubjectId).SingleAsync()));
        Assert.Equal(1, await factory.ExecuteCatalogAsync(db => db.PlatformAudits.CountAsync()));

        var alternate = Initial() with { Action = "set", ExpectedMarker = first.SubjectId, ExpectedVersion = 1 };
        Assert.Equal("Applied", await Apply(factory, alternate));
        // Reproduce a restored marker whose subject did not retain platform approval.
        await factory.ExecuteScopeAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<CatalogUser>>();
            var user = await users.FindByNameAsync(owner.UserName);
            Assert.True((await users.RemoveFromRoleAsync(user!, ManageAccountsRole)).Succeeded);
            return true;
        });
        var missing = next with { PreviousRoles = [], ExpectedVersion = 2 };
        Assert.Equal("Rejected", await Apply(factory, alternate with
        {
            RequestId = Guid.NewGuid(), ExpectedVersion = 2, Create = false,
            ExpectedRoles = [ManageAccountsRole], Roles = [],
        }, null));
        Assert.Equal("Rejected", await Apply(factory, Initial() with
        {
            Action = "set", ExpectedVersion = 2, ExpectedMarker = first.SubjectId,
        }));
        using var lastManager = await Login(factory, alternate.UserName);
        Assert.Equal(HttpStatusCode.OK, (await lastManager.GetAsync(Auth + "/me")).StatusCode);
        Assert.Equal("Rejected", await Apply(factory, missing));
        Assert.Equal("Rejected", await Apply(factory, missing with { Action = "initial", RequestId = Guid.NewGuid(),
            PreviousSubjectId = null }));
        var rescue = missing with { Action = "recover", RequestId = Guid.NewGuid() };
        Assert.Equal("Applied", await Apply(factory, rescue));
        await AssertClosed(session, Auth + "/me");
        using var recovered = await Login(factory, rescue.UserName);
        Assert.Equal(HttpStatusCode.OK, (await recovered.GetAsync(Auth + "/me")).StatusCode);
    }

    [Fact]
    public async Task Legacy_manager_without_marker_cannot_be_bypassed_by_an_initial_grant()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        await using var factory = new AuthWebApplicationFactory(server.ConnectionString);
        await factory.InitializeAsync();
        var owner = await factory.SeedUserAsync("unmarked_legacy");
        await factory.ExecuteScopeAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<CatalogUser>>();
            var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var user = await users.FindByNameAsync(owner.UserName);
            Assert.True((await roles.CreateAsync(new IdentityRole<Guid>(ManageAccountsRole) { Id = Guid.NewGuid() })).Succeeded);
            Assert.True((await users.AddToRoleAsync(user!, ManageAccountsRole)).Succeeded);
            return true;
        });
        using var old = await Login(factory, owner.UserName);
        Assert.Equal("Rejected", await Apply(factory, Initial()));
        var rescue = Initial() with
        {
            Action = "recover", PreviousSubjectId = owner.SubjectId, PreviousRoles = [ManageAccountsRole],
        };
        Assert.Equal("Applied", await Apply(factory, rescue));
        await AssertClosed(old, Auth + "/me");
        Assert.Equal(rescue.SubjectId, await factory.ExecuteCatalogAsync(db => db.InitialOperators.Select(x => x.SubjectId).SingleAsync()));
        using var successor = await Login(factory, rescue.UserName);
        Assert.Equal(HttpStatusCode.OK, (await successor.GetAsync(Auth + "/me")).StatusCode);
    }

    private PlatformChange Initial() => new(Guid.NewGuid(), approverId, executorId,
        DateTimeOffset.UtcNow.AddSeconds(-2), DateTimeOffset.UtcNow.AddMinutes(5), Cluster, Catalog, 0, null,
        "initial", Guid.NewGuid(), "dedicated_" + Guid.NewGuid().ToString("N"), true,
        [], [ManageAccountsRole], null, []);

    private sealed class SimulatedAuditFailure : Exception { }

    private Task<string> Apply(AuthWebApplicationFactory factory, PlatformChange request,
        string? password = Secret, bool failAudit = false)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request);
        byte[] Sign(RSA key) => key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var approved = PlatformApproval.Verify(bytes, approverId, approver.ExportSubjectPublicKeyInfoPem(), Sign(approver),
            executorId, executor.ExportSubjectPublicKeyInfoPem(), Sign(executor));
        return factory.ExecuteScopeAsync(async services =>
        {
            var db = services.GetRequiredService<CatalogDbContext>();
            if (failAudit)
                db.SavingChanges += (_, _) =>
                {
                    if (db.ChangeTracker.Entries<CatalogPlatformAudit>().Any())
                        throw new SimulatedAuditFailure();
                };
            var service = ActivatorUtilities.CreateInstance<PlatformAdministration>(services);
            return await service.ApplyAsync(approved, password);
        });
    }

    private static async Task<HttpClient> Login(AuthWebApplicationFactory factory, string userName)
    {
        var client = factory.CreateHttpsClient(handleCookies: true);
        using var login = await client.PostAsJsonAsync(Auth + "/login", new { userName, password = Secret });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.ReadAccessTokenAsync()).AccessToken);
        return client;
    }

    private static async Task AssertClosed(HttpClient client, string path)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Auth + "/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(Auth + "/refresh", null)).StatusCode);
    }

    public void Dispose()
    {
        approver.Dispose();
        executor.Dispose();
    }
}
