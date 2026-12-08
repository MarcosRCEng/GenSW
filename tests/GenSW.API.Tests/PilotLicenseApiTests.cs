using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using GenSW.Infrastructure.Accounts;
using GenSW.Infrastructure.Authentication;
using GenSW.Infrastructure.Catalog;
using GenSW.Infrastructure.Persistence;
using ImageMagick;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace GenSW.API.Tests;

public sealed partial class AccountEnrollmentApiTests
{
    private const string PilotOperator = "pilot-operator@example.test";
    private const string PilotA = "pilot-a@example.test";
    private const string PilotB = "pilot-b@example.test";
    private const string LicensePath = "/api/v1/auth/license";
    private const string PlatformAccounts = "/api/v1/platform/accounts";

    [Fact]
    public async Task Invited_pilot_licenses_enforce_the_module_per_request_without_renewing_the_session()
    {
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        using var paths = new TestPaths();
        Directory.CreateDirectory(paths.VolumeGate);
        var settings = await PrepareClusterAsync(server, paths);
        var browserManifest = Environment.GetEnvironmentVariable("GENSW_597_BROWSER_MANIFEST");
        var browserApiDll = Environment.GetEnvironmentVariable("GENSW_597_BROWSER_API_DLL");
        if (browserManifest is not null && browserApiDll is not null)
        {
            var keys = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(paths.Secrets)!, "pilot-test-key-ring"));
            var protection = DataProtectionProvider.Create(keys, builder => builder.SetApplicationName("GenSW"));
            _ = protection.CreateProtector("initialize-pilot-test").Protect("synthetic");
            settings["DataProtection:KeyRingDirectory"] = keys.FullName;
        }
        await using var catalog = Central(server.ConnectionString);
        var operatorId = await AddPilotOperatorAsync(catalog);

        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
        });
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = false,
        });
        using var platformLogin = await client.PostAsJsonAsync("/api/v1/platform/auth/login",
            new { userName = PilotOperator, password = SyntheticPassword });
        var platformToken = await ReadAccessTokenAsync(platformLogin);

        var a = await EnrollPilotAsync(client, paths, server, platformToken, PilotA);
        var b = await EnrollPilotAsync(client, paths, server, platformToken, PilotB);
        var speciesId = Guid.NewGuid();
        var animalId = Guid.NewGuid();
        var imageId = Guid.NewGuid();
        var original = Guid.NewGuid().ToString("N") + ".png";
        var thumbnail = Guid.NewGuid().ToString("N") + ".png";
        var pixelsA = await SeedPilotAnimalAsync(a, "Animal piloto A", MagickColors.Red);
        var pixelsB = await SeedPilotAnimalAsync(b, "Animal piloto B", MagickColors.Blue);

        using var loginA = await SignInAsync(client, PilotA);
        using var loginB = await SignInAsync(client, PilotB);
        var tokenA = await ReadAccessTokenAsync(loginA);
        var tokenB = await ReadAccessTokenAsync(loginB);
        var selfA = await ReadLicenseAsync(ProbeAsync(client, HttpMethod.Get, LicensePath, tokenA));
        var selfB = await ReadLicenseAsync(ProbeAsync(client, HttpMethod.Get, LicensePath, tokenB));
        Assert.Equal(a.AccountId, selfA.AccountId);
        Assert.Equal(b.AccountId, selfB.AccountId);
        Assert.Equal("pending", selfB.Status);
        Assert.Empty(selfB.Modules);

        var animal = $"/api/v1/animais/{animalId}";
        var image = animal + $"/imagens/{imageId}/conteudo";
        const string resolve = "/api/v1/animais/qr/resolver";
        const string finance = "/api/v1/financeiro/configuracao";
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Get, animal, tokenB));
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, animal, "invalid"), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, LicensePath, platformToken), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, $"{PlatformAccounts}/{b.AccountId}/license", tokenA),
            HttpStatusCode.Unauthorized);
        await AssertStatusAsync(SetLicense(a, true, selfA.Revision, tokenA), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(SetLicense(a, true, selfA.Revision, platformToken, "https://invalid.example.test"),
            HttpStatusCode.Forbidden);
        var lookup = await ReadLicenseAsync(ProbeAsync(client, HttpMethod.Post, $"{PlatformAccounts}/license/lookup",
            platformToken, new { userName = PilotA.ToUpperInvariant() }));
        Assert.Equal(a.AccountId, lookup.AccountId);

        var grants = await Task.WhenAll(
            ReadLicenseAsync(SetLicense(a, true, selfA.Revision, platformToken)),
            ReadLicenseAsync(SetLicense(a, true, selfA.Revision, platformToken)));
        Assert.All(grants, grant =>
        {
            Assert.Equal(selfA.Revision + 1, grant.Revision);
            Assert.Equal(new[] { "animais" }, grant.Modules);
        });
        await AssertStatusAsync(SetLicense(a, false, selfA.Revision, platformToken), HttpStatusCode.Conflict);
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Get, finance, tokenA));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Get, "/api/v1/pessoas", tokenA));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Get,
            $"/api/v1/variedades/{animalId}/imagens/{imageId}/conteudo", tokenA));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Post, "/api/v1/propriedades", tokenA, new { nome = "fora" }));
        foreach (var id in new[] { "/especies", $"/especies/{speciesId}", "/racas", "/variedades", "/propriedades" })
            await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, "/api/v1" + id, tokenA), HttpStatusCode.OK);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, "/api/v1/animais", tokenA), HttpStatusCode.OK);

        object AnimalUpdate(string name) => new { codigoInterno = "SYN-597", nome = name, especieId = speciesId, sexo = 2, escopo = 1 };
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Put, animal, tokenA, AnimalUpdate("Animal piloto A editado")), HttpStatusCode.OK);
        Assert.Equal("Animal piloto A editado", (await ReadJsonAsync(ProbeAsync(client, HttpMethod.Get, animal, tokenA))).GetProperty("nome").GetString());

        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var weight = new { dataMedicao = date, pesoGramas = 640, tipoMarco = 1 };
        var egg = new { dataPostura = date, pesoGramas = 48 };
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Post, animal + "/pesagens", tokenA, weight), HttpStatusCode.Created);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Post, animal + "/producoes-ovos", tokenA, egg), HttpStatusCode.Created);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, animal + "/pesagens", tokenA), HttpStatusCode.OK);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, animal + "/producoes-ovos", tokenA), HttpStatusCode.OK);

        var qr = (await ReadJsonAsync(ProbeAsync(client, HttpMethod.Get, animal + "/qr", tokenA))).GetProperty("token").GetString();
        Assert.Equal(animalId, (await ReadJsonAsync(ProbeAsync(client, HttpMethod.Post, resolve, tokenA, new { token = qr })))
            .GetProperty("animalId").GetGuid());
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Get, image, tokenB));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Post, resolve, tokenB, new { token = qr }));

        // Both grants are valid. Equal resource IDs still address different accounts.
        await AssertStatusAsync(SetLicense(b, true, selfB.Revision, platformToken), HttpStatusCode.OK);
        Assert.Equal("Animal piloto B", (await ReadJsonAsync(ProbeAsync(client, HttpMethod.Get, animal, tokenB))).GetProperty("nome").GetString());
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Post, resolve, tokenB, new { token = qr }), HttpStatusCode.NotFound);
        foreach (var (version, index) in new[] { ("visualizacao", 0), ("miniatura", 1) })
        {
            await AssertPngAsync(tokenA, version, pixelsA[index]);
            await AssertPngAsync(tokenB, version, pixelsB[index]);
        }

        var revokes = await Task.WhenAll(
            ReadLicenseAsync(SetLicense(a, false, grants[0].Revision, platformToken)),
            ReadLicenseAsync(SetLicense(a, false, grants[0].Revision, platformToken)));
        Assert.All(revokes, revoke =>
        {
            Assert.Equal("revoked", revoke.Status);
            Assert.Equal(grants[0].Revision + 1, revoke.Revision);
            Assert.Empty(revoke.Modules);
        });
        foreach (var path in new[] { "/api/v1/animais", animal, animal + "/pesagens", animal + "/producoes-ovos",
                     image, image + "?versao=miniatura", animal + "/qr" })
            await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Get, path, tokenA));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Put, animal, tokenA, AnimalUpdate("Bloqueado")));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Post, animal + "/pesagens", tokenA, weight));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Post, animal + "/producoes-ovos", tokenA, egg));
        await AssertLicenseDeniedAsync(ProbeAsync(client, HttpMethod.Post, resolve, tokenA, new { token = qr }));
        Assert.Equal("revoked", (await ReadLicenseAsync(ProbeAsync(client, HttpMethod.Get, LicensePath, tokenA))).Status);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, "/api/v1/auth/me", tokenA), HttpStatusCode.OK);
        await AssertStatusAsync(ProbeAsync(client, HttpMethod.Get, animal, tokenB), HttpStatusCode.OK);

        var audit = await catalog.LicenseAudits.AsNoTracking().Where(row => row.AccountId == a.AccountId)
            .OrderBy(row => row.Revision).ThenBy(row => row.Result).Select(row => new { row.OperatorId, row.Revision, row.Result, row.OccurredAtUtc })
            .ToListAsync();
        Assert.Equal(new[] { LicenseChangeResult.Applied, LicenseChangeResult.Unchanged, LicenseChangeResult.RevisionConflict,
            LicenseChangeResult.Applied, LicenseChangeResult.Unchanged }, audit.Select(row => row.Result));
        Assert.All(audit, row =>
        {
            Assert.Equal(operatorId, row.OperatorId);
            Assert.NotEqual(default, row.OccurredAtUtc);
        });

        if (browserManifest is not null && browserApiDll is not null)
        {
            await AssertStatusAsync(SetLicense(a, true, revokes[0].Revision, platformToken), HttpStatusCode.OK);
            var licenseB = await ReadLicenseAsync(ProbeAsync(client, HttpMethod.Get, LicensePath, tokenB));
            await AssertStatusAsync(SetLicense(b, false, licenseB.Revision, platformToken), HttpStatusCode.OK);
            await RunPilotBrowserAsync(settings, browserManifest, browserApiDll, animalId, imageId);
        }

        Task<HttpResponseMessage> SetLicense(CatalogBinding binding, bool granted, long expectedRevision,
            string token, string? origin = null) =>
            ProbeAsync(client, HttpMethod.Put, $"{PlatformAccounts}/{binding.AccountId}/license/animais",
                token, new { granted, expectedRevision }, origin);

        async Task AssertPngAsync(string token, string version, byte[] expected)
        {
            using var response = await ProbeAsync(client, HttpMethod.Get, image + "?versao=" + version, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync());
        }

        async Task<byte[][]> SeedPilotAnimalAsync(CatalogBinding binding, string name, IMagickColor<byte> color)
        {
            await VerifyHistoryAsync(server, binding);
            await using var scope = app.Services.CreateAsyncScope();
            var account = await catalog.Accounts.AsNoTracking().SingleAsync(row => row.Id == binding.AccountId);
            var destination = await scope.ServiceProvider.GetRequiredService<IAccountDestinationVerifier>()
                .VerifyAsync(account, binding, default);
            var root = Path.Combine(paths.VolumeGate, binding.VolumeRef);
            Assert.Equal(root, destination.PrivateRoot);
            Assert.Equal(binding.VolumeId.ToString("D"), File.ReadAllText(Path.Combine(root, PrivateVolume.MarkerName)));
            using var full = new MagickImage(color, 24, 24);
            using var small = new MagickImage(color, 12, 12);
            var png = full.ToByteArray(MagickFormat.Png);
            var thumb = small.ToByteArray(MagickFormat.Png);
            await File.WriteAllBytesAsync(Path.Combine(root, original), png);
            await File.WriteAllBytesAsync(Path.Combine(root, thumbnail), thumb);
            await using var db = new GenSWDbContext(destination.DatabaseOptions);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Especies" ("Id","NomeComum","Ovipara","Ativo","CreatedAtUtc","UpdatedAtUtc")
                    VALUES ({speciesId},'Ave sintética',true,true,now(),now());
                INSERT INTO "Animais" ("Id","CodigoInterno","Nome","EspecieId","Sexo","Escopo","Ativo","CreatedAtUtc","UpdatedAtUtc")
                    VALUES ({animalId},'SYN-597',{name},{speciesId},2,1,true,now(),now());
                INSERT INTO "ImagensAnimal" ("Id","AnimalId","ArquivoKey","MiniaturaKey","Legenda","Ordem","Ativa",
                    "Representativa","Mime","Largura","Altura","TamanhoBytes","CreatedAtUtc","UpdatedAtUtc")
                    VALUES ({imageId},{animalId},{original},{thumbnail},'Foto sintética',0,true,true,'image/png',24,24,{png.Length},now(),now());
                """);
            return [png, thumb];
        }
    }

    [Fact]
    public async Task Catalog_upgrade_separates_provisioning_from_existing_accounts_and_reapplies_without_changes()
    {
        const string previous = "20261128183835_AccountEnrollment";
        const string target = "20261207222117_PilotAccountLicense";
        await using var server = await EphemeralPostgreSql.StartAsync(clusterName: Cluster);
        await using var catalog = Central(server.ConnectionString);
        var migrator = catalog.GetService<IMigrator>();
        Assert.Empty(await catalog.Database.GetAppliedMigrationsAsync());
        await migrator.MigrateAsync(previous);
        Assert.Equal(catalog.Database.GetMigrations().TakeWhile(id => id != target), await catalog.Database.GetAppliedMigrationsAsync());

        var published = await AddOldAccountAsync(CatalogAccountState.Active, enrollment: true);
        var provisioning = await AddOldAccountAsync(CatalogAccountState.Pending, enrollment: true);
        var adoption = await AddOldAccountAsync(CatalogAccountState.Pending, enrollment: false);
        var sql = migrator.GenerateScript(previous, target, MigrationsSqlGenerationOptions.Idempotent);
        await catalog.Database.ExecuteSqlRawAsync(sql);
        Assert.Equal(catalog.Database.GetMigrations(), await catalog.Database.GetAppliedMigrationsAsync());
        var accounts = await catalog.Accounts.AsNoTracking().ToDictionaryAsync(row => row.Id);
        Assert.Equal("compatibility", AccountLicense.From(accounts[published]).Status);
        Assert.Equal("compatibility", AccountLicense.From(accounts[adoption]).Status);
        Assert.Equal("pending", AccountLicense.From(accounts[provisioning]).Status);

        await catalog.Accounts.Where(row => row.Id == provisioning)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.AnimalsGranted, true).SetProperty(row => row.LicenseRevision, 2));
        await catalog.Database.ExecuteSqlRawAsync(sql);
        Assert.Equal(catalog.Database.GetMigrations(), await catalog.Database.GetAppliedMigrationsAsync());
        var retained = await catalog.Accounts.AsNoTracking().SingleAsync(row => row.Id == provisioning);
        Assert.Equal("active", AccountLicense.From(retained).Status);
        Assert.Equal(2, retained.LicenseRevision);

        async Task<Guid> AddOldAccountAsync(CatalogAccountState state, bool enrollment)
        {
            var userId = Guid.NewGuid();
            var id = Guid.NewGuid();
            var alias = id.ToString("N");
            catalog.Users.Add(new() { Id = userId, UserName = alias, NormalizedUserName = alias, IsActive = true });
            await catalog.SaveChangesAsync();
            await catalog.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CatalogAccounts" ("Id", "SubjectId", "Confirmed", "State", "AccessGeneration")
                VALUES ({id}, {userId}, true, {(int)state}, 1);
                """);
            if (!enrollment)
                return id;

            var binding = new CatalogBinding
            {
                Id = Guid.NewGuid(), AccountId = id, Revision = 1, DatabaseId = Guid.NewGuid(), ErpActorId = Guid.NewGuid(),
                DatabaseName = alias, VolumeId = Guid.NewGuid(), VolumeRef = alias, ExpectedMigration = Migration,
                Published = state == CatalogAccountState.Active, Ready = state == CatalogAccountState.Active,
            };
            var now = DateTimeOffset.UtcNow;
            catalog.Bindings.Add(binding);
            catalog.Enrollments.Add(new()
            {
                Id = Guid.NewGuid(), AccountId = id, BindingId = binding.Id,
                Email = alias + "@example.test", NormalizedEmail = alias + "@example.test",
                CreatedAtUtc = now, CodeIssuedAtUtc = now, CodeExpiresAtUtc = now.AddHours(1), CodeConsumedAtUtc = now,
                ProvisioningStage = "reserved", // Publication can commit before the enrollment worker updates its stage.
            });
            await catalog.SaveChangesAsync();
            return id;
        }
    }

    private static async Task<Guid> AddPilotOperatorAsync(CatalogDbContext catalog)
    {
        var user = new CatalogUser
        {
            Id = Guid.NewGuid(), UserName = PilotOperator, NormalizedUserName = PilotOperator.ToUpperInvariant(),
            IsActive = true, DisplayName = "Operador sintético", SecurityStamp = Guid.NewGuid().ToString("N"),
        };
        user.PasswordHash = new PasswordHasher<CatalogUser>().HashPassword(user, SyntheticPassword);
        var role = new IdentityRole<Guid>(PlatformAuthentication.ManageAccountsRole)
        {
            Id = Guid.NewGuid(), NormalizedName = PlatformAuthentication.ManageAccountsRole.ToUpperInvariant(),
        };
        catalog.Users.Add(user);
        catalog.Roles.Add(role);
        catalog.UserRoles.Add(new() { UserId = user.Id, RoleId = role.Id });
        await catalog.SaveChangesAsync();
        return user.Id;
    }

    private static async Task<CatalogBinding> EnrollPilotAsync(HttpClient client, TestPaths paths,
        EphemeralPostgreSql server, string operatorToken, string email)
    {
        var issued = await ReadJsonAsync(ProbeAsync(client, HttpMethod.Post, $"{PlatformAccounts}/enrollment-invitations",
            operatorToken, new { email }));
        var invitation = issued.GetProperty("path").GetString()!.Split("#convite=")[1];
        var enrollmentId = await RequestAsync(client, email, invitation, Guid.NewGuid());
        await AssertStatusAsync(SignInAsync(client, email), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(ConfirmAsync(client, enrollmentId, Assert.Single(Pickup(paths, enrollmentId))), HttpStatusCode.Accepted);
        await WaitForAsync(async () => await StatusAsync(client, enrollmentId) == "active");
        await using var catalog = Central(server.ConnectionString);
        var enrollment = await catalog.Enrollments.AsNoTracking().SingleAsync(row => row.Id == enrollmentId);
        return await catalog.Bindings.AsNoTracking().SingleAsync(row => row.Id == enrollment.BindingId);
    }

    private static async Task<HttpResponseMessage> ProbeAsync(HttpClient client, HttpMethod method, string path, string token,
        object? body = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<string> ReadAccessTokenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
    }

    private static async Task<JsonElement> ReadJsonAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<AccountLicense> ReadLicenseAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountLicense>())!;
    }

    private static async Task AssertLicenseDeniedAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("licenca_acesso_negado", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private static async Task RunPilotBrowserAsync(Dictionary<string, string> settings, string manifest, string apiDll,
        Guid animalId, Guid imageId)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var apiUrl = $"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
        listener.Stop();
        var start = new ProcessStartInfo("dotnet") { CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add(apiDll);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add(apiUrl);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        foreach (var (key, value) in settings)
            start.Environment[key.Replace(":", "__")] = value;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Synthetic pilot API failed to start.");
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
                apiUrl, animalId, imageId, accountA = PilotA, accountB = PilotB, operatorLogin = PilotOperator, password = SyntheticPassword,
            }));
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7));
            while (!File.Exists(manifest + ".done"))
                await Task.Delay(150, deadline.Token);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            File.Delete(manifest);
            File.Delete(manifest + ".done");
        }
    }
}
