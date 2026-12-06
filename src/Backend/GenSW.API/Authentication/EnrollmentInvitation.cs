using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace GenSW.API.Authentication;

public sealed class EnrollmentInvitation(IDataProtectionProvider protection)
{
    public const int MaximumTokenLength = 2048;
    public const int MaximumLifetimeMinutes = 24 * 60;
    private readonly ITimeLimitedDataProtector protector = protection
        .CreateProtector("GenSW.EnrollmentInvitation.v1").ToTimeLimitedDataProtector();

    public string Issue(string email, DateTimeOffset expiration) => protector.Protect(email, expiration);

    public string? Read(string token)
    {
        try
        {
            return protector.Unprotect(token);
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public static bool IsEligibleAddress(string address) =>
        MailAddress.TryCreate(address, out var mail) && mail.Address == address &&
        address.All(character => char.IsAsciiLetterOrDigit(character) || "-._@+".Contains(character));
}
