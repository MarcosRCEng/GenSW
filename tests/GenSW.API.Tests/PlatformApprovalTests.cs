using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GenSW.Infrastructure.Authentication;
using GenSW.Infrastructure.Identity;
using Xunit;

namespace GenSW.API.Tests;

public sealed class PlatformApprovalTests(PlatformApprovalTests.Signers keys) : IClassFixture<PlatformApprovalTests.Signers>
{
    private readonly PlatformChange change = new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5),
        "synthetic", "catalog_test", 0, null, "initial", Guid.NewGuid(), "test.reader", true,
        [], [PlatformAuthentication.ManageAccountsRole], null, []);

    [Fact]
    public void Both_detached_signatures_cover_the_exact_bytes_and_the_result_cannot_be_repurposed()
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(change);
        var expected = Convert.ToHexString(SHA256.HashData(payload));
        var approved = Signed(payload);
        Array.Clear(payload);
        approved.Change.Roles[0] = PlatformAuthentication.LicenseGrantRole;

        Assert.Equal(expected, approved.Hash);
        Assert.Equal(change.RequestId, approved.Change.RequestId);
        Assert.Equal(change.Roles, approved.Change.Roles);
    }

    [Fact]
    public void Altered_payload_wrong_signer_missing_signature_or_other_padding_is_rejected()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(change);
        var approver = Sign(keys.Approver, bytes);
        var executor = Sign(keys.Executor, bytes);
        Refuse(() => Verify([.. bytes, (byte)' '], approver, executor));
        Refuse(() => Verify(bytes, executor, approver));
        Refuse(() => Verify(bytes, [], executor));
        Refuse(() => Verify(bytes, approver, []));
        Refuse(() => Verify(bytes, approver, approver));
        var pkcs = keys.Approver.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Refuse(() => Verify(bytes, pkcs, executor));
        executor[0] ^= 1;
        Refuse(() => Verify(bytes, approver, executor));
    }

    [Fact]
    public void Trust_is_pinned_by_identity_and_distinct_public_keys()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(change);
        var approver = Sign(keys.Approver, bytes);
        var executor = Sign(keys.Executor, bytes);
        var sameKey = "\n" + keys.Approver.ExportSubjectPublicKeyInfoPem().ReplaceLineEndings("\r\n") + "\n";
        Refuse(() => Verify(bytes, approver, Sign(keys.Approver, bytes), executorPem: sameKey));
        Refuse(() => Verify(bytes, approver, executor, executorPem: keys.Executor.ExportRSAPrivateKeyPem()));
        Refuse(() => Verify(bytes, approver, executor, executorPem: sameKey + keys.Executor.ExportSubjectPublicKeyInfoPem()));
        Refuse(() => Verify(bytes, approver, executor, executorPem: "invalid"));

        Refuse(() => Signed(change with { ApproverId = Guid.NewGuid() }));
        Refuse(() => Signed(change with { ExecutorId = Guid.NewGuid() }));
        Refuse(() => Signed(change with { ApproverId = change.ExecutorId }));
        foreach (var signer in new[] { change.ApproverId, change.ExecutorId })
        {
            Refuse(() => Signed(change with { SubjectId = signer }));
            Refuse(() => Signed(change with { Action = "replace", PreviousSubjectId = signer }));
        }
    }

    [Fact]
    public void Even_correctly_signed_json_must_contain_every_exact_field_once()
    {
        var json = JsonSerializer.Serialize(change);
        var node = JsonNode.Parse(json)!.AsObject();
        foreach (var name in node.Select(pair => pair.Key).ToArray())
        {
            var incomplete = node.DeepClone().AsObject();
            incomplete.Remove(name);
            Refuse(() => Signed(Encoding.UTF8.GetBytes(incomplete.ToJsonString())));
        }

        foreach (var invalid in new[]
        {
            json.Replace("\"Action\"", "\"action\""),
            json.Replace("\"Create\":true", "\"Create\":1"),
            json.Insert(1, "\"Create\":false,"),
            json.Insert(1, "\"Cr\\u0065ate\":false,"),
            json.Insert(1, "\"ApproverPublicKey\":\"other\","),
            json.Insert(1, "/* comment */"),
            json.Replace("+00:00", ""),
            json.Replace("+00:00", "+01:00"),
            json + "{}",
        })
            Refuse(() => Signed(Encoding.UTF8.GetBytes(invalid)));
    }

    [Fact]
    public void Invalid_identifiers_roles_and_oversized_inputs_are_rejected()
    {
        var reader = PlatformAuthentication.ManageAccountsRole;
        Refuse(() => Signed(change with { RequestId = Guid.Empty }));
        Refuse(() => Signed(change with { SubjectId = Guid.Empty }));
        Refuse(() => Signed(change with { ExpectedMarker = Guid.Empty }));
        Refuse(() => Signed(change with { Action = "set ", ExpectedVersion = -1 }));
        Refuse(() => Signed(change with { UserName = "ambiguous " }));
        Refuse(() => Signed(change with { Database = "db\nname" }));
        Refuse(() => Signed(change with { Roles = [reader, reader] }));
        Refuse(() => Signed(change with { Roles = [null!] }));
        Refuse(() => Signed(change with { PreviousRoles = null! }));
        Refuse(() => Signed(change with { ExpectedRoles = ["Admin"] }));
        Refuse(() => Signed(new byte[PlatformApproval.MaxRequestBytes + 1]));
    }

    private AuthorizedPlatformChange Signed(PlatformChange request) =>
        Signed(JsonSerializer.SerializeToUtf8Bytes(request));

    private AuthorizedPlatformChange Signed(byte[] bytes) =>
        Verify(bytes, Sign(keys.Approver, bytes), Sign(keys.Executor, bytes));

    private AuthorizedPlatformChange Verify(byte[] bytes, byte[] first, byte[] second, string? executorPem = null) =>
        PlatformApproval.Verify(bytes,
            change.ApproverId, keys.Approver.ExportSubjectPublicKeyInfoPem(), first,
            change.ExecutorId, executorPem ?? keys.Executor.ExportSubjectPublicKeyInfoPem(), second);

    private static byte[] Sign(RSA key, byte[] bytes) =>
        key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    private static void Refuse(Func<AuthorizedPlatformChange> verify) =>
        Assert.Throws<PlatformApprovalRejectedException>(() => verify());

    public sealed class Signers : IDisposable
    {
        public RSA Approver { get; } = RSA.Create(2048);
        public RSA Executor { get; } = RSA.Create(2048);

        public void Dispose()
        {
            Approver.Dispose();
            Executor.Dispose();
        }
    }
}
