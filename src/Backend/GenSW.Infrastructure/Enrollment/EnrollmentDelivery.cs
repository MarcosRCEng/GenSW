using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GenSW.Infrastructure.Accounts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace GenSW.Infrastructure.Enrollment;

public sealed class EnrollmentDelivery(IConfiguration configuration, IHostEnvironment environment)
{
    private readonly IConfigurationSection settings = configuration.GetSection("Enrollment:Delivery");

    internal void VerifyConfiguration()
    {
        var valid = settings["Mode"] switch
        {
            "SyntheticPickup" => environment.IsEnvironment("Testing") &&
                Path.IsPathFullyQualified(settings["PickupDirectory"] ?? "") &&
                Directory.Exists(settings["PickupDirectory"]),
            "Smtp" => !environment.IsEnvironment("Testing") &&
                settings.GetValue<bool>("ExternalDeliveryAuthorized") &&
                !string.IsNullOrWhiteSpace(settings["Host"]) &&
                settings.GetValue<int>("Port") is > 0 and <= 65535 &&
                MailAddress.TryCreate(settings["From"], out _) &&
                !string.IsNullOrWhiteSpace(settings["User"]) &&
                !string.IsNullOrWhiteSpace(settings["Password"]),
            _ => false,
        };
        if (!valid)
            throw new InvalidOperationException("Enrollment delivery is not configured for this environment.");
        if (settings["Mode"] == "SyntheticPickup")
        {
            var directory = settings["PickupDirectory"]!;
            PrivateVolume.VerifyDirectory(directory);
            if (!OperatingSystem.IsWindows() &&
                (File.GetUnixFileMode(directory) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                    UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                throw new InvalidOperationException("Enrollment pickup directory must be private.");
        }
    }

    internal Task SendAsync(Guid enrollmentId, string email, string code, CancellationToken ct) =>
        SendAsync(enrollmentId, email, "Código de inscrição no GenSW",
            $"Seu código de inscrição no GenSW é {code}. Ele vale por 10 minutos e pode ser usado uma vez. " +
            "Se você não solicitou a inscrição, ignore esta mensagem.", new { enrollmentId, email, code }, ct);

    public Task SendPasswordResetAsync(Guid grantId, string email, string code, CancellationToken ct) =>
        SendAsync(grantId, email, "Redefinição de senha no GenSW",
            $"Identificador da redefinição: {grantId:D}\nCódigo: {code}\n" +
            "O código é de uso único. Se você não solicitou suporte para redefinir a senha, ignore esta mensagem.",
            new { grantId, email, code }, ct);

    private async Task SendAsync(Guid id, string email, string subject, string body, object syntheticMessage, CancellationToken ct)
    {
        VerifyConfiguration();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        if (settings["Mode"] == "SyntheticPickup")
        {
            var directory = settings["PickupDirectory"]!;
            var path = Path.Combine(directory, $"{id:N}-{Guid.NewGuid():N}");
            try
            {
                await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(syntheticMessage), deadline.Token);
                File.Move(path + ".tmp", path + ".json");
            }
            finally
            {
                File.Delete(path + ".tmp");
            }
            return;
        }

        using var message = new MailMessage(settings["From"]!, email, subject, body);
        using var client = new SmtpClient(settings["Host"]!, settings.GetValue<int>("Port"))
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(settings["User"], settings["Password"]),
        };
        await client.SendMailAsync(message, deadline.Token);
    }
}

public sealed class EnrollmentCode
{
    private readonly byte[] key;

    public EnrollmentCode(IConfiguration configuration)
    {
        try { key = Convert.FromBase64String(configuration["Enrollment:CodeKey"] ?? ""); }
        catch (FormatException) { throw new InvalidOperationException("Enrollment code key is invalid."); }
        if (key.Length < 32)
            throw new InvalidOperationException("Enrollment code key is invalid.");
    }

    internal static string Create() => RandomNumberGenerator.GetInt32(1_000_000)
        .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    internal byte[] Digest(Guid enrollmentId, string code) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{enrollmentId:N}:{code}"));

    internal bool Verify(Guid enrollmentId, byte[] digest, string code) =>
        code.Length == 6 && code.All(char.IsAsciiDigit) &&
        CryptographicOperations.FixedTimeEquals(digest, Digest(enrollmentId, code));
}
