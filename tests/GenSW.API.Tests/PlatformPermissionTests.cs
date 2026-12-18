using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GenSW.Application.Authentication;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static GenSW.Infrastructure.Authentication.PlatformAuthentication;

namespace GenSW.API.Tests;

[Collection(AuthApiCollection.Name)]
public sealed class PlatformPermissionTests(AuthWebApplicationFactory factory)
{
    private const string Auth = "/api/v1/platform/auth";
    private const string Accounts = "/api/v1/platform/accounts";

    [Theory]
    [InlineData(AccessRole)]
    [InlineData(ManageAccountsRole)]
    [InlineData(LicenseGrantRole)]
    [InlineData(LicenseRevokeRole)]
    [InlineData(DiagnosticsReaderRole)]
    [InlineData(InvitationIssuerRole)]
    [InlineData(PasswordResetIssuerRole)]
    [InlineData(AccountDeactivatorRole)]
    public async Task Single_role_allows_only_its_own_operations(string role)
    {
        var target = await factory.SeedUserAsync($"account_{Guid.NewGuid():N}");
        var name = await CreateOperatorAsync(role);
        using var client = factory.CreateHttpsClient();
        using var login = await LoginAsync(client, name);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var (token, _) = await login.ReadAccessTokenAsync();
        using var me = await client.GetWithBearerAsync($"{Auth}/me", token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(new[] { role }, (await me.Content.ReadFromJsonAsync<PlatformUserResult>())!.Roles);
        using var erp = await client.GetWithBearerAsync("/api/v1/auth/me", token);
        Assert.Equal(HttpStatusCode.Unauthorized, erp.StatusCode);
        await CheckRoutesAsync(client, target, role);
    }

    [Fact]
    public async Task Neither_anonymous_nor_local_erp_roles_can_access_platform_operations()
    {
        var target = await factory.SeedUserAsync($"admin_{Guid.NewGuid():N}", roles: ["Admin", ManageAccountsRole]);
        using var client = factory.CreateHttpsClient();
        await CheckRoutesAsync(client, target, null);
        using var denied = await LoginAsync(client, target.UserName);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var erp = await client.LoginAsync(target.UserName, target.Password);
        Assert.Equal(HttpStatusCode.OK, erp.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await erp.ReadAccessTokenAsync()).AccessToken);
        await CheckRoutesAsync(client, target, null);
    }

    [Fact]
    public async Task Read_and_the_exact_decision_are_required_even_for_conflicts()
    {
        var target = await factory.SeedUserAsync($"pilot_{Guid.NewGuid():N}");
        var account = await factory.ExecuteCatalogAsync(async catalog =>
        {
            var row = await catalog.Accounts.SingleAsync(a => a.SubjectId == target.SubjectId);
            row.LicenseCohort = LicenseCohort.Pilot;
            await catalog.SaveChangesAsync();
            return row.Id;
        });
        using var grant = factory.CreateHttpsClient();
        using var revoke = factory.CreateHttpsClient();
        using var grantLogin = await LoginAsync(grant, await CreateOperatorAsync(ManageAccountsRole, LicenseGrantRole));
        using var revokeLogin = await LoginAsync(revoke, await CreateOperatorAsync(ManageAccountsRole, LicenseRevokeRole));
        var path = $"{Accounts}/{account}/license/animais";
        using var refusedGrant = await revoke.PutAsJsonAsync(path, new { granted = true, expectedRevision = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, refusedGrant.StatusCode);
        using var applied = await grant.PutAsJsonAsync(path, new { granted = true, expectedRevision = 1 });
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        using var refusedRevoke = await grant.PutAsJsonAsync(path, new { granted = false, expectedRevision = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, refusedRevoke.StatusCode);
        using var conflict = await revoke.PutAsJsonAsync(path, new { granted = false, expectedRevision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var revoked = await revoke.PutAsJsonAsync(path, new { granted = false, expectedRevision = 2 });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal("revoked", (await revoked.Content.ReadFromJsonAsync<AccountLicense>())!.Status);
        var audit = await factory.ExecuteCatalogAsync(catalog => catalog.LicenseAudits
            .Where(a => a.AccountId == account).OrderBy(a => a.Revision).ThenBy(a => a.Result)
            .Select(a => a.Result).ToArrayAsync());
        Assert.Equal([LicenseChangeResult.Applied, LicenseChangeResult.RevisionConflict, LicenseChangeResult.Applied], audit);
    }

    [Fact]
    public async Task Losing_the_last_known_role_invalidates_access_and_refresh_even_with_an_unrelated_role()
    {
        var name = await CreateOperatorAsync(ManageAccountsRole, "Admin");
        using var client = factory.CreateHttpsClient();
        using var login = await LoginAsync(client, name);
        using var me = await client.GetAsync($"{Auth}/me");
        Assert.Equal(new[] { ManageAccountsRole }, (await me.Content.ReadFromJsonAsync<PlatformUserResult>())!.Roles);
        await factory.ExecuteScopeAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<CatalogUser>>();
            var user = await users.FindByNameAsync(name);
            Assert.True((await users.RemoveFromRoleAsync(user!, ManageAccountsRole)).Succeeded);
            return true;
        });
        await AssertSessionDeniedAsync(client, login);
        using var denied = await LoginAsync(client, name);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task Logout_revokes_the_platform_session()
    {
        using var client = factory.CreateHttpsClient();
        using var login = await LoginAsync(client, await CreateOperatorAsync(ManageAccountsRole));
        using var logout = await client.PostWithCookieAsync($"{Auth}/logout", login.GetIssuedCookie());
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await AssertSessionDeniedAsync(client, login);
    }

    private static async Task AssertSessionDeniedAsync(HttpClient client, HttpResponseMessage login)
    {
        using var me = await client.GetAsync($"{Auth}/me");
        using var license = await client.GetAsync($"{Accounts}/{Guid.NewGuid()}/license");
        using var refresh = await client.PostWithCookieAsync($"{Auth}/refresh", login.GetIssuedCookie());
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, license.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    private async Task CheckRoutesAsync(HttpClient client, SeededUser target, string? role)
    {
        var id = await factory.ExecuteCatalogAsync(c => c.Accounts.Where(a => a.SubjectId == target.SubjectId)
            .Select(a => a.Id).SingleAsync());
        var denied = role is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
        var read = role == ManageAccountsRole ? HttpStatusCode.OK : denied;
        var path = $"{Accounts}/{id}";
        using var get = await client.GetAsync($"{path}/license");
        using var lookup = await client.PostAsJsonAsync($"{Accounts}/license/lookup", new { target.UserName });
        Assert.Equal(read, get.StatusCode);
        Assert.Equal(read, lookup.StatusCode);
        foreach (var granted in new[] { true, false })
        {
            using var change = await client.PutAsJsonAsync($"{path}/license/animais", new { granted, expectedRevision = 1 });
            Assert.Equal(denied, change.StatusCode);
        }
        using var diagnostics = await client.GetAsync($"{path}/diagnostics");
        using var invitation = await client.PostAsJsonAsync($"{Accounts}/enrollment-invitations", new { email = "pilot@example.test" });
        using var reset = await client.PostAsync($"{path}/password-reset", null);
        // A random missing ID exercises authorization without deactivating the shared fixture's ERP account.
        using var deactivate = await client.PostAsync($"{Accounts}/{Guid.NewGuid()}/deactivate", null);
        Assert.Equal(role == DiagnosticsReaderRole ? HttpStatusCode.OK : denied, diagnostics.StatusCode);
        Assert.Equal(role == InvitationIssuerRole ? HttpStatusCode.OK : denied, invitation.StatusCode);
        Assert.Equal(role == PasswordResetIssuerRole ? HttpStatusCode.Accepted : denied, reset.StatusCode);
        Assert.Equal(role == AccountDeactivatorRole ? HttpStatusCode.NotFound : denied, deactivate.StatusCode);
        Assert.False(await factory.ExecuteCatalogAsync(c => c.LicenseAudits.AnyAsync(a => a.AccountId == id)));
    }

    private Task<string> CreateOperatorAsync(params string[] names) =>
        factory.ExecuteScopeAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<CatalogUser>>();
            var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var name = $"operator_{Guid.NewGuid():N}";
            var user = new CatalogUser { Id = Guid.NewGuid(), UserName = name, IsActive = true };
            Assert.True((await users.CreateAsync(user, AuthWebApplicationFactory.ValidPassword)).Succeeded);
            foreach (var role in names)
                if (!await roles.RoleExistsAsync(role))
                    Assert.True((await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() })).Succeeded);
            Assert.True((await users.AddToRolesAsync(user, names)).Succeeded);
            return name;
        });

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName)
    {
        var response = await client.PostAsJsonAsync($"{Auth}/login", new { userName, password = AuthWebApplicationFactory.ValidPassword });
        if (response.IsSuccessStatusCode)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.ReadAccessTokenAsync()).AccessToken);
        return response;
    }
}
