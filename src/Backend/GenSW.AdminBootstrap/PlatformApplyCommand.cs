using System.Text;
using GenSW.Infrastructure;
using GenSW.Infrastructure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class PlatformApplyCommand
{
    internal static async Task<int> RunAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
            return Reject();

        try
        {
            // No host defaults, command-line overrides, appsettings files or user secrets.
            var approval = PlatformApproval.Verify(
                ReadFile("RequestFile", PlatformApproval.MaxRequestBytes),
                Id("ApproverId"), PublicKey("ApproverPublicKeyFile"),
                ReadFile("ApproverSignatureFile", PlatformApproval.MaxSignatureBytes),
                Id("ExecutorId"), PublicKey("ExecutorPublicKeyFile"),
                ReadFile("ExecutorSignatureFile", PlatformApproval.MaxSignatureBytes));
            var change = approval.Change;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:GenSWCatalog"] = Environment.GetEnvironmentVariable("ConnectionStrings__GenSWCatalog"),
            }).Build();
            var services = new ServiceCollection();
            services.AddLogging(logging => logging.ClearProviders());
            services.AddIdentityPersistence(configuration);
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<PlatformAdministration>();
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var administration = scope.ServiceProvider.GetRequiredService<PlatformAdministration>();
            if (!administration.ValidWindow(change))
                return Reject();

            Confirm("UUID da solicitação", change.RequestId);
            Confirm("UUID do executor", change.ExecutorId);
            Confirm("Cluster", change.Cluster);
            Confirm("Banco do catálogo", change.Database);
            Confirm("Ação", change.Action);
            Confirm("UUID do destinatário", change.SubjectId);
            Confirm("Login do destinatário", change.UserName);
            if (change.PreviousSubjectId is Guid previous)
                Confirm("UUID do substituído", previous);

            string? password = null;
            if (change.Create || change.Action != "set" ||
                change.Roles.Except(change.ExpectedRoles, StringComparer.Ordinal).Any())
            {
                password = ReadHidden("Destinatário, digite sua senha pessoal");
                if (string.IsNullOrWhiteSpace(password) ||
                    change.Create && password != ReadHidden("Destinatário, confirme a senha pessoal"))
                    return Reject();
            }

            var result = await administration.ApplyAsync(approval, password);
            switch (result)
            {
                case "Applied":
                case "Unchanged":
                case "Replay":
                    Console.WriteLine(result);
                    return 0;
                default:
                    return Reject();
            }
        }
        catch (Exception error) when (error is PlatformApprovalRejectedException or OperationCanceledException)
        {
            return Reject();
        }
        catch (Exception)
        {
            // Database, filesystem and configuration exceptions may contain private data.
            Console.Error.WriteLine("Falha na operação. Confira a auditoria antes de repetir.");
            return 3;
        }
    }

    private static Guid Id(string name) =>
        Guid.TryParseExact(Environment.GetEnvironmentVariable("PlatformApproval__" + name), "D", out var id)
            ? id : throw new PlatformApprovalRejectedException();

    private static string PublicKey(string name) =>
        new UTF8Encoding(false, true).GetString(ReadFile(name, PlatformApproval.MaxPublicKeyBytes));

    private static byte[] ReadFile(string name, int limit)
    {
        var path = Environment.GetEnvironmentVariable("PlatformApproval__" + name);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new PlatformApprovalRejectedException();
        using var input = File.OpenRead(path);
        var length = input.Length;
        if (length <= 0 || length > limit)
            throw new PlatformApprovalRejectedException();
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new PlatformApprovalRejectedException();
        return bytes;
    }

    private static void Confirm(string prompt, Guid expected)
    {
        if (!string.Equals(ReadHidden(prompt), expected.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new PlatformApprovalRejectedException();
    }

    private static void Confirm(string prompt, string expected)
    {
        if (!string.Equals(ReadHidden(prompt), expected, StringComparison.Ordinal))
            throw new PlatformApprovalRejectedException();
    }

    private static string ReadHidden(string prompt)
    {
        Console.Write(prompt + " (sem eco) ");
        var buffer = new char[1024];
        var count = 0;
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    return new string(buffer, 0, count);
                if (key.Key == ConsoleKey.Escape)
                    throw new OperationCanceledException();
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (count > 0)
                        buffer[--count] = default;
                    continue;
                }
                if (char.IsControl(key.KeyChar) || count == buffer.Length)
                    throw new PlatformApprovalRejectedException();
                buffer[count++] = key.KeyChar;
            }
        }
        finally
        {
            Array.Clear(buffer);
            Console.WriteLine();
        }
    }

    private static int Reject()
    {
        Console.Error.WriteLine("Operação de plataforma recusada.");
        return 2;
    }
}
