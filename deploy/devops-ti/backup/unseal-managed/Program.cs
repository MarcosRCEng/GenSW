using Microsoft.AspNetCore.DataProtection;

// The restore wrapper pipes stdout privately and creates the role without passing
// the password on a command line. Keep purposes aligned with ProvisionedAccountResources.
if (!Console.IsOutputRedirected || args.Length != 4 || args[2] is not ("Runtime" or "Fence" or "Migrator") ||
    !Directory.Exists(args[0]) || !File.Exists(args[3]))
    return 2;

try
{
    var provider = DataProtectionProvider.Create(new DirectoryInfo(args[0]),
        builder => builder.SetApplicationName("GenSW").DisableAutomaticKeyGeneration());
    var protector = provider.CreateProtector("GenSW.ProvisionedAccount.PostgreSql.v1", args[1], args[2]);
    Console.Out.Write(protector.Unprotect(File.ReadAllText(args[3])));
    return 0;
}
catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Managed credential could not be unsealed.");
    return 1;
}
