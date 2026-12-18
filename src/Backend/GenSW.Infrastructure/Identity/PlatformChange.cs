namespace GenSW.Infrastructure.Identity;

public sealed record PlatformChange(
    Guid RequestId, Guid ApproverId, Guid ExecutorId,
    DateTimeOffset IssuedAtUtc, DateTimeOffset ExpiresAtUtc,
    string Cluster, string Database, long ExpectedVersion, Guid? ExpectedMarker,
    string Action, Guid SubjectId, string UserName, bool Create,
    string[] ExpectedRoles, string[] Roles, Guid? PreviousSubjectId, string[] PreviousRoles);

// Only the signature verifier can turn an external request into an authorized operation.
public sealed class AuthorizedPlatformChange
{
    private readonly PlatformChange change;

    internal AuthorizedPlatformChange(PlatformChange change, string hash)
    {
        this.change = Copy(change);
        Hash = hash;
    }

    public PlatformChange Change => Copy(change);
    public string Hash { get; }

    private static PlatformChange Copy(PlatformChange source) => source with
    {
        ExpectedRoles = [.. source.ExpectedRoles],
        Roles = [.. source.Roles],
        PreviousRoles = [.. source.PreviousRoles],
    };
}
