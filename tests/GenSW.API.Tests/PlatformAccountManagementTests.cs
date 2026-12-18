using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GenSW.Application.Authentication;
using GenSW.Infrastructure.Authentication;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace GenSW.API.Tests;

public sealed partial class AccountIsolationApiTests
{
    private sealed record SyntheticResetMessage(Guid GrantId, string Email, string Code);

    [Fact]
    public async Task Platform_reset_is_transactional_and_deactivation_reconciles_without_deleting_data()
    {
        await using var server = await EphemeralPostgreSql.StartAsync();
        using var volumes = new SyntheticVolumes();
        var a = new SyntheticAccount("a", volumes.Root);
        var b = new SyntheticAccount("b", volumes.Root);
        await ProvisionAsync(server, a, b,
            [PlatformAuthentication.InvitationIssuerRole, PlatformAuthentication.PasswordResetIssuerRole,
                PlatformAuthentication.AccountDeactivatorRole],
            Environment.GetEnvironmentVariable("GENSW_582_REVIEWED_CATALOG_SQL_SHA256"),
            Environment.GetEnvironmentVariable("GENSW_582_REVIEWED_ERP_SQL_SHA256"));
        await using (var connection = new NpgsqlConnection(Connection(server, b.DbName)))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, """
                INSERT INTO "AspNetRoles" ("Id","Name","NormalizedName") VALUES (@role,'Admin','ADMIN');
                INSERT INTO "AspNetUserRoles" ("UserId","RoleId") VALUES (@actor,@role);
                """, ("role", Guid.NewGuid()), ("actor", ActorId));
        }
        const string supportWithoutManagement = "suporte-sintetico-582";
        const string verifiedEmail = "titular-sintetico-582@example.invalid";
        await using (var catalog = Catalog(Connection(server, CatalogName)))
        {
            var owner = await catalog.Users.SingleAsync(row => row.UserName == b.Login);
            owner.Email = verifiedEmail;
            owner.NormalizedEmail = verifiedEmail.ToUpperInvariant();
            owner.EmailConfirmed = true;
            var user = new CatalogUser
            {
                Id = Guid.NewGuid(), UserName = supportWithoutManagement, IsActive = true,
                NormalizedUserName = supportWithoutManagement.ToUpperInvariant(), DisplayName = "Suporte sintético",
            };
            user.PasswordHash = new PasswordHasher<CatalogUser>().HashPassword(user, AuthWebApplicationFactory.ValidPassword);
            var role = new IdentityRole<Guid>(PlatformAuthentication.AccessRole)
            {
                Id = Guid.NewGuid(), NormalizedName = PlatformAuthentication.AccessRole.ToUpperInvariant(),
            };
            catalog.AddRange(user, role, new IdentityUserRole<Guid> { UserId = user.Id, RoleId = role.Id });
            await catalog.SaveChangesAsync();
        }
        var pickup = Directory.CreateDirectory(Path.Combine(volumes.Root, "synthetic-pickup")).FullName;
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(pickup, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var settings = Settings(server, a, b);
        settings["Enrollment:Delivery:Mode"] = "SyntheticPickup";
        settings["Enrollment:Delivery:PickupDirectory"] = pickup;
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
        });
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
        });
        var originalSession = await LoginAsync(client, b);
        using var currentUser = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", originalSession.Token);
        Assert.Equal(HttpStatusCode.OK, currentUser.StatusCode);
        Assert.Contains("Admin", (await currentUser.Content.ReadFromJsonAsync<CurrentUserResult>())!.Roles);
        var platformManager = await LoginAsync(client, a, platform: true);
        using var supportLogin = await LoginResponseAsync(client, supportWithoutManagement, platform: true);
        Assert.Equal(HttpStatusCode.OK, supportLogin.StatusCode);
        var support = (await supportLogin.Content.ReadFromJsonAsync<TokenResult>())!;

        var accountPath = $"/api/v1/platform/accounts/{b.Account}";
        const string invitationPath = "/api/v1/platform/accounts/enrollment-invitations";
        using var deniedErpInvite = await SendAsync(client, HttpMethod.Post, invitationPath, originalSession.Token,
            content: JsonContent.Create(new { email = "convidado@example.test" }));
        using var deniedSupportInvite = await SendAsync(client, HttpMethod.Post, invitationPath, support.AccessToken,
            content: JsonContent.Create(new { email = "convidado@example.test" }));
        Assert.Equal(HttpStatusCode.Unauthorized, deniedErpInvite.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSupportInvite.StatusCode);
        using var issuedInvitation = await SendAsync(client, HttpMethod.Post, invitationPath, platformManager.Token,
            content: JsonContent.Create(new { email = "convidado@example.test", validForMinutes = 30 }));
        Assert.Equal(HttpStatusCode.OK, issuedInvitation.StatusCode);
        var invitePayload = await issuedInvitation.Content.ReadFromJsonAsync<JsonElement>();
        var issuedPath = invitePayload.GetProperty("path").GetString()!;
        Assert.StartsWith("/cadastro#convite=", issuedPath);
        Assert.DoesNotContain("convidado@example.test", issuedPath);
        Assert.Empty(Directory.GetFiles(pickup));
        var resetPath = accountPath + "/password-reset";
        var deactivatePath = accountPath + "/deactivate";
        using var deniedReset = await SendAsync(client, HttpMethod.Post, resetPath, originalSession.Token);
        using var deniedDeactivate = await SendAsync(client, HttpMethod.Post, deactivatePath, originalSession.Token);
        using var deniedSupport = await SendAsync(client, HttpMethod.Post, resetPath, support.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedReset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedDeactivate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSupport.StatusCode);
        using var missingAccount = await SendAsync(client, HttpMethod.Post,
            $"/api/v1/platform/accounts/{Guid.NewGuid()}/password-reset", platformManager.Token);
        Assert.Equal(HttpStatusCode.Accepted, missingAccount.StatusCode);
        Assert.Empty(Directory.GetFiles(pickup));

        var expired = await IssueGrantAsync();
        await using (var catalog = Catalog(Connection(server, CatalogName)))
        {
            var issued = DateTimeOffset.UtcNow.AddMinutes(-20);
            await catalog.Set<CatalogPasswordResetGrant>().Where(row => row.Id == expired.GrantId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(row => row.IssuedAtUtc, issued)
                    .SetProperty(row => row.ExpiresAtUtc, issued.AddMinutes(15)));
        }
        const string newPassword = "senha sintética atualizada #582";
        using var expiredResponse = await CompleteAsync(expired, newPassword);
        Assert.Equal(HttpStatusCode.BadRequest, expiredResponse.StatusCode);
        var replaced = await IssueGrantAsync();
        var grant = await IssueGrantAsync();
        using var deniedCompletion = await SendAsync(client, HttpMethod.Post,
            $"/api/v1/auth/password-reset/{grant.GrantId}/complete", originalSession.Token,
            content: JsonContent.Create(new { password = newPassword }));
        Assert.Equal(HttpStatusCode.BadRequest, deniedCompletion.StatusCode);
        using var oldGrantResponse = await CompleteAsync(replaced, newPassword);
        Assert.Equal(HttpStatusCode.BadRequest, oldGrantResponse.StatusCode);
        using var wrong = await CompleteAsync(grant with { Code = new string('0', CatalogPasswordResets.CodeLength) }, newPassword);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using var weakPassword = await CompleteAsync(grant, "short");
        Assert.Equal(HttpStatusCode.BadRequest, weakPassword.StatusCode);
        await AssertAnimalAsync(client, originalSession.Token, b.Name);

        var concurrent = await Task.WhenAll(CompleteAsync(grant, newPassword), CompleteAsync(grant, newPassword));
        using var first = concurrent[0];
        using var second = concurrent[1];
        Assert.Equal(new[] { 204, 400 }, concurrent.Select(response => (int)response.StatusCode).Order());
        using var revokedSession = await SendAsync(client, HttpMethod.Get, $"/api/v1/animais/{AnimalId}", originalSession.Token);
        using var revokedRefresh = await RefreshAsync(client, originalSession);
        using var rejectedOldPassword = await LoginResponseAsync(client, b.Login);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedSession.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedRefresh.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, rejectedOldPassword.StatusCode);
        await using (var catalog = Catalog(Connection(server, CatalogName)))
        {
            var stored = await catalog.Set<CatalogPasswordResetGrant>().SingleAsync(row => row.Id == grant.GrantId);
            Assert.Equal(stored.SubjectId, stored.ConsumedBySubjectId);
            Assert.NotNull(stored.ConsumedAtUtc);
            Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(grant.Code)), stored.Digest);
        }
        using var activeLogin = await LoginResponseAsync(client, b.Login, password: newPassword);
        Assert.Equal(HttpStatusCode.OK, activeLogin.StatusCode);
        var active = (await activeLogin.Content.ReadFromJsonAsync<TokenResult>())!;
        var activeCookie = Assert.Single(activeLogin.Headers.GetValues("Set-Cookie")).Split(';')[0];
        var activeSession = new Session(active.AccessToken, active.SessionId, activeCookie);
        var bytesBefore = await File.ReadAllBytesAsync(Path.Combine(b.Root, OriginalKey));
        var offline = b.Root + "-offline";
        Directory.Move(b.Root, offline);
        try
        {
            using var pending = await SendAsync(client, HttpMethod.Post, deactivatePath, platformManager.Token);
            Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
            using var deniedLogin = await LoginResponseAsync(client, b.Login, password: newPassword);
            using var deniedRefresh = await RefreshAsync(client, activeSession);
            Assert.Equal(HttpStatusCode.Unauthorized, deniedLogin.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, deniedRefresh.StatusCode);
        }
        finally
        {
            Directory.Move(offline, b.Root);
        }
        using var reconciled = await SendAsync(client, HttpMethod.Post, deactivatePath, platformManager.Token);
        using var repeated = await SendAsync(client, HttpMethod.Post, deactivatePath, platformManager.Token);
        using var deactivatedLogin = await LoginResponseAsync(client, b.Login, password: newPassword);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, deactivatedLogin.StatusCode);
        Assert.Equal(bytesBefore, await File.ReadAllBytesAsync(Path.Combine(b.Root, OriginalKey)));
        await using (var connection = new NpgsqlConnection(Connection(server, b.DbName)))
        {
            await connection.OpenAsync();
            Assert.Equal(b.Name, await ScalarAsync(connection, """
                SELECT "Nome" FROM "Animais" WHERE "CodigoInterno" = 'SYN-581'
                """));
        }

        async Task<SyntheticResetMessage> IssueGrantAsync()
        {
            var priorFiles = Directory.GetFiles(pickup).ToHashSet();
            using var response = await SendAsync(client, HttpMethod.Post, resetPath, platformManager.Token,
                content: JsonContent.Create(new { email = "ignorar@example.invalid" }));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            var message = Assert.Single(Directory.GetFiles(pickup), file => !priorFiles.Contains(file));
            var content = JsonSerializer.Deserialize<SyntheticResetMessage>(await File.ReadAllTextAsync(message),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal(verifiedEmail, content.Email);
            return content;
        }

        Task<HttpResponseMessage> CompleteAsync(SyntheticResetMessage grantForTest, string password) =>
            SendAsync(client, HttpMethod.Post, $"/api/v1/auth/password-reset/{grantForTest.GrantId}/complete",
                content: JsonContent.Create(new { grantForTest.Code, password }));
    }
}
