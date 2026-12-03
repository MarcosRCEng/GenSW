using System.Security.Cryptography;
using System.Text;
using GenSW.Application.Accounts;
using GenSW.Infrastructure;
using GenSW.Infrastructure.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal static class LegacyAdoptionCommand
{
    internal static async Task<int> RunAsync(HostApplicationBuilder builder, string command)
    {
        var configuration = builder.Configuration;
        var keyRing = configuration["DataProtection:KeyRingDirectory"];
        if (string.IsNullOrWhiteSpace(keyRing) || !Path.IsPathFullyQualified(keyRing) || !Directory.Exists(keyRing) ||
            !Guid.TryParse(configuration["LegacyAdoption:AccountId"], out var accountId) || accountId == Guid.Empty)
            return Reject();

        builder.Logging.ClearProviders();
        try
        {
            builder.Services.AddInfrastructure(configuration);
            builder.Services.AddDataProtection().SetApplicationName("GenSW")
                .PersistKeysToFileSystem(new DirectoryInfo(keyRing)).DisableAutomaticKeyGeneration();
            builder.Services.AddScoped<AccountProvisioner>();
            builder.Services.AddScoped<LegacyAccountAdoption>();

            using var host = builder.Build();
            await using var scope = host.Services.CreateAsyncScope();
            var adoption = scope.ServiceProvider.GetRequiredService<LegacyAccountAdoption>();
            switch (command)
            {
                case "legacy-reserve":
                    if (!Guid.TryParse(configuration["LegacyAdoption:ErpActorId"], out var actorId))
                        return Reject();
                    var reservation = await adoption.ReserveAsync(accountId, configuration["LegacyAdoption:UserName"] ?? "",
                        configuration["LegacyAdoption:DisplayName"] ?? "", actorId, CancellationToken.None);
                    Console.WriteLine($"Reserva fechada. Vínculo {reservation.BindingId:D}, banco {reservation.DatabaseName}, volume {reservation.VolumeId:D}.");
                    break;
                case "legacy-verify":
                    if (!TryGetBinding(out var verifyBinding))
                        return Reject();
                    await adoption.VerifyAsync(accountId, verifyBinding, CancellationToken.None);
                    Console.WriteLine("Restauração verificada. Vínculo pronto e fechado.");
                    break;
                case "legacy-publish":
                    if (!TryGetBinding(out var publishBinding) || Console.IsInputRedirected)
                        return Reject();
                    var password = ReadHidden("Senha inicial da conta: ");
                    if (password != ReadHidden("Repita a senha: "))
                        return Reject();
                    await adoption.PublishAsync(accountId, publishBinding, password, CancellationToken.None);
                    Console.WriteLine("Vínculo publicado.");
                    break;
                default:
                    return Reject();
            }

            return 0;
        }
        catch (Exception error) when (error is AccountUnavailableException or IOException or UnauthorizedAccessException
                                      or InvalidOperationException or ArgumentException or OperationCanceledException
                                      or DbUpdateException or CryptographicException)
        {
            return Reject();
        }

        bool TryGetBinding(out Guid bindingId) =>
            Guid.TryParse(configuration["LegacyAdoption:BindingId"], out bindingId) && bindingId != Guid.Empty;
    }

    private static string ReadHidden(string prompt)
    {
        Console.Write(prompt);
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Escape)
                throw new OperationCanceledException();
            if (key.Key == ConsoleKey.Backspace && text.Length > 0)
                text.Length--;
            if (!char.IsControl(key.KeyChar) && text.Length < 1025)
                text.Append(key.KeyChar);
        }

        Console.WriteLine();
        return text.ToString();
    }

    private static int Reject()
    {
        Console.Error.WriteLine("A operação de adoção legada foi recusada. Confira a identidade e o estado autorizados.");
        return 2;
    }
}
