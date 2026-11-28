using System.Security.Cryptography;
using GenSW.Application.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GenSW.Infrastructure.Accounts;

internal enum ProvisionedRole { Runtime, Fence, Migrator }

// Only this provider interprets managed references. It never falls back to a
// configured legacy connection or root for a reference in the reserved namespace.
internal sealed class ProvisionedAccountResources(IConfiguration configuration, IDataProtectionProvider protection)
{
    private const string Section = "EnrollmentProvisioning";
    private const string Prefix = "gensw582_";
    private const UnixFileMode PrivateDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static string Reference(Guid bindingId) => Prefix + bindingId.ToString("N");

    internal static bool IsManaged(string reference) => reference.StartsWith(Prefix, StringComparison.Ordinal);

    internal string ExpectedCluster => Setting("ExpectedClusterName");
    internal string MigrationTarget => Setting("MigrationTarget");
    internal string MigrationSqlSha256 => Setting("MigrationSqlSha256");

    internal NpgsqlConnectionStringBuilder AdministrationConnection()
    {
        var value = new NpgsqlConnectionStringBuilder(Setting("ProvisionerConnection"))
        {
            Enlist = false,
            Pooling = false,
            IncludeErrorDetail = false,
            SearchPath = "pg_catalog",
            Timeout = 5,
            CommandTimeout = 30,
        };
        if (string.IsNullOrWhiteSpace(value.Host) || value.Host.Contains(',') ||
            string.IsNullOrWhiteSpace(value.Username) || string.IsNullOrWhiteSpace(value.Database) ||
            IsManaged(value.Database) || !string.IsNullOrEmpty(value.Options) || value.Multiplexing ||
            value.NoResetOnClose)
            throw new AccountUnavailableException();
        return value;
    }

    internal string Connection(string reference, string databaseName, ProvisionedRole role)
    {
        if (databaseName != reference)
            throw new AccountUnavailableException();
        var value = AdministrationConnection();
        value.Database = databaseName;
        value.Username = RoleName(reference, role);
        value.Password = ReadPassword(reference, role);
        value.SearchPath = "public";
        // The runtime holds account-scoped leases and its own restricted credentials.
        value.Pooling = role == ProvisionedRole.Runtime;
        return value.ConnectionString;
    }

    internal static string RoleName(string reference, ProvisionedRole role)
    {
        ValidateReference(reference);
        return reference + (role switch
        {
            ProvisionedRole.Runtime => "_rt",
            ProvisionedRole.Fence => "_fence",
            ProvisionedRole.Migrator => "_owner",
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        });
    }

    internal string Volume(string reference)
    {
        ValidateReference(reference);
        return Path.Combine(PrivateVolume.CanonicalPath(Setting("VolumeRoot")), reference);
    }

    internal void PrepareVolume(string reference, Guid volumeId)
    {
        var volume = Volume(reference);
        var parent = Path.GetDirectoryName(volume)!;
        PrivateVolume.VerifyDirectory(parent);
        if (!Directory.Exists(volume))
        {
            // Publish a complete marker and root together. An interrupted temporary
            // directory never qualifies as the reserved volume on the next attempt.
            var staging = Path.Combine(parent, $".creating-{Guid.NewGuid():N}");
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(staging);
            else
                Directory.CreateDirectory(staging, PrivateDirectoryMode);
            try
            {
                File.WriteAllText(Path.Combine(staging, PrivateVolume.MarkerName), volumeId.ToString("D"));
                Directory.Move(staging, volume);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    File.Delete(Path.Combine(staging, PrivateVolume.MarkerName));
                    Directory.Delete(staging);
                }
            }
        }
        PrivateVolume.Verify(volume, volumeId);
    }

    internal void PreparePassword(string reference, ProvisionedRole role, bool roleAlreadyExists)
    {
        var path = SecretPath(reference, role);
        if (File.Exists(path))
        {
            _ = ReadPassword(reference, role);
            return;
        }
        if (roleAlreadyExists)
            throw new AccountUnavailableException();

        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var encrypted = Protector(reference, role).Protect(password);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".creating-{Guid.NewGuid():N}");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = PrivateFileMode;
            using (var stream = new FileStream(temporary, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(encrypted);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal string ReadPassword(string reference, ProvisionedRole role)
    {
        var path = SecretPath(reference, role);
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
            file.Length is < 1 or > 4096 ||
            (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & ~PrivateFileMode) != 0))
            throw new AccountUnavailableException();
        try
        {
            return Protector(reference, role).Unprotect(File.ReadAllText(path));
        }
        catch (CryptographicException)
        {
            throw new AccountUnavailableException();
        }
    }

    private IDataProtector Protector(string reference, ProvisionedRole role) =>
        protection.CreateProtector("GenSW.ProvisionedAccount.PostgreSql.v1", reference, role.ToString());

    private string SecretPath(string reference, ProvisionedRole role)
    {
        var root = PrivateVolume.CanonicalPath(Setting("SecretRoot"));
        var volumeRoot = PrivateVolume.CanonicalPath(Setting("VolumeRoot"));
        PrivateVolume.VerifyDirectory(root);
        if (PrivateVolume.Overlaps(root, volumeRoot) ||
            (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(root) & ~PrivateDirectoryMode) != 0))
            throw new AccountUnavailableException();
        return Path.Combine(root, $"{RoleName(reference, role)}.protected");
    }

    private string Setting(string key) => configuration[$"{Section}:{key}"] is { Length: > 0 } value &&
        !string.IsNullOrWhiteSpace(value) ? value : throw new AccountUnavailableException();

    private static void ValidateReference(string reference)
    {
        if (!IsManaged(reference) || !Guid.TryParseExact(reference[Prefix.Length..], "N", out var binding) ||
            binding == Guid.Empty || Reference(binding) != reference)
            throw new AccountUnavailableException();
    }
}
