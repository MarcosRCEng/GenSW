namespace GenSW.Infrastructure.Catalog;

// Keep the decision legible even when a recovery omits one of the login identities.
public sealed class CatalogPlatformAudit
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public required string RequestHash { get; set; }
    public Guid ApproverId { get; set; }
    public Guid ExecutorId { get; set; }
    public Guid SubjectId { get; set; }
    public required string Action { get; set; }
    public required string BeforeRoles { get; set; }
    public required string AfterRoles { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public required string Result { get; set; }
}
