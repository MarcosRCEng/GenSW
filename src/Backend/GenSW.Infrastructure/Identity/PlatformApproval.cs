using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using GenSW.Infrastructure.Authentication;

namespace GenSW.Infrastructure.Identity;

/// <summary>The two signing identities and public keys come from the trusted launcher, never from the request.</summary>
public static class PlatformApproval
{
    public const int MaxRequestBytes = 16 * 1024;
    public const int MaxPublicKeyBytes = 4096;
    public const int MaxSignatureBytes = 1024;

    private static readonly JsonSerializerOptions Strict = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 2,
    };

    public static AuthorizedPlatformChange Verify(
        ReadOnlySpan<byte> payload,
        Guid approverId, string approverPublicKeyPem, ReadOnlySpan<byte> approverSignature,
        Guid executorId, string executorPublicKeyPem, ReadOnlySpan<byte> executorSignature)
    {
        if (payload.IsEmpty || payload.Length > MaxRequestBytes ||
            approverId == Guid.Empty || executorId == Guid.Empty || approverId == executorId)
            throw new PlatformApprovalRejectedException();

        // Verify, deserialize and audit the very same immutable snapshot, including whitespace.
        var bytes = payload.ToArray();
        var hash = SHA256.HashData(bytes);
        try
        {
            using var approver = ReadPublicKey(approverPublicKeyPem);
            using var executor = ReadPublicKey(executorPublicKeyPem);
            if (approver.ExportParameters(false).Modulus!.AsSpan().SequenceEqual(executor.ExportParameters(false).Modulus) ||
                !Matches(approver, hash, approverSignature) || !Matches(executor, hash, executorSignature))
                throw new PlatformApprovalRejectedException();

            var change = Parse(bytes);
            if (change.ApproverId != approverId || change.ExecutorId != executorId ||
                change.SubjectId == approverId || change.SubjectId == executorId ||
                change.PreviousSubjectId == approverId || change.PreviousSubjectId == executorId)
                throw new PlatformApprovalRejectedException();

            return new AuthorizedPlatformChange(change, Convert.ToHexString(hash));
        }
        catch (Exception error) when (error is CryptographicException or JsonException or ArgumentException
                                      or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            // Parser diagnostics may contain private fields.
            throw new PlatformApprovalRejectedException();
        }
    }

    private static RSA ReadPublicKey(string pem)
    {
        if (string.IsNullOrWhiteSpace(pem) || pem.Length > MaxPublicKeyBytes)
            throw new PlatformApprovalRejectedException();

        var text = pem.AsSpan().Trim();
        if (!PemEncoding.TryFind(text, out var fields) || !text[fields.Label].SequenceEqual("PUBLIC KEY") ||
            text[fields.Location].Length != text.Length)
            throw new PlatformApprovalRejectedException();

        var key = RSA.Create();
        try
        {
            var der = Convert.FromBase64String(text[fields.Base64Data].ToString());
            key.ImportSubjectPublicKeyInfo(der, out var consumed);
            if (consumed != der.Length || key.KeySize is < 2048 or > 8192)
                throw new PlatformApprovalRejectedException();
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static bool Matches(RSA key, byte[] hash, ReadOnlySpan<byte> signature) =>
        signature.Length == key.KeySize / 8 &&
        key.VerifyHash(hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    private static PlatformChange Parse(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
        var root = document.RootElement;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        // Constructor binding alone would accept absent nullable, boolean and numeric fields.
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(field => !fields.Add(field.Name)) ||
            fields.Count != typeof(PlatformChange).GetProperties().Length)
            throw new PlatformApprovalRejectedException();

        var change = root.Deserialize<PlatformChange>(Strict);
        if (change is null || change.RequestId == Guid.Empty || change.SubjectId == Guid.Empty ||
            change.PreviousSubjectId == Guid.Empty || change.PreviousSubjectId == change.SubjectId ||
            change.ExpectedMarker == Guid.Empty || change.ExpectedVersion < 0 ||
            change.Action is not ("initial" or "set" or "replace" or "recover") ||
            !ExplicitUtc(root.GetProperty(nameof(change.IssuedAtUtc))) ||
            !ExplicitUtc(root.GetProperty(nameof(change.ExpiresAtUtc))) ||
            !ValidName(change.Cluster) || !ValidName(change.Database) || !ValidName(change.UserName) ||
            !ValidRoles(change.ExpectedRoles) || !ValidRoles(change.Roles) || !ValidRoles(change.PreviousRoles))
            throw new PlatformApprovalRejectedException();

        return change;
    }

    private static bool ExplicitUtc(JsonElement value)
    {
        var text = value.GetString()!;
        return text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal);
    }

    private static bool ValidName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value == value.Trim() && !value.Any(char.IsControl);

    private static bool ValidRoles(string[]? roles) =>
        roles is not null && roles.Length <= PlatformAuthentication.Roles.Count &&
        roles.All(role => PlatformAuthentication.Roles.Contains(role, StringComparer.Ordinal)) &&
        roles.Distinct(StringComparer.Ordinal).Count() == roles.Length;
}

public sealed class PlatformApprovalRejectedException : Exception
{
    public PlatformApprovalRejectedException() : base("A autorização de plataforma foi recusada.") { }
}
