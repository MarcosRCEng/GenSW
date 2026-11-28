using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GenSW.Infrastructure.Catalog;

internal sealed class CatalogPasswordResetGrant
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public Guid SubjectId { get; init; }
    public Guid IssuedBySubjectId { get; init; }
    public byte[] Digest { get; init; } = [];
    public DateTimeOffset IssuedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public DateTimeOffset? ReplacedAtUtc { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }
    public Guid? ConsumedBySubjectId { get; set; }
}

internal sealed class CatalogPasswordResetGrantConfiguration : IEntityTypeConfiguration<CatalogPasswordResetGrant>
{
    public void Configure(EntityTypeBuilder<CatalogPasswordResetGrant> grant)
    {
        grant.ToTable("CatalogPasswordResetGrants", table =>
        {
            table.HasCheckConstraint("CK_CatalogPasswordResetGrants_Digest", "length(\"Digest\") = 32");
            table.HasCheckConstraint("CK_CatalogPasswordResetGrants_Expiry", "\"ExpiresAtUtc\" > \"IssuedAtUtc\"");
        });
        grant.HasOne<CatalogAccount>().WithMany().HasForeignKey(row => new { row.AccountId, row.SubjectId })
            .HasPrincipalKey(row => new { row.Id, row.SubjectId }).OnDelete(DeleteBehavior.Restrict);
        grant.HasOne<CatalogUser>().WithMany().HasForeignKey(row => row.IssuedBySubjectId).OnDelete(DeleteBehavior.Restrict);
        grant.HasOne<CatalogUser>().WithMany().HasForeignKey(row => row.ConsumedBySubjectId).OnDelete(DeleteBehavior.Restrict);
        grant.HasIndex(row => row.SubjectId).IsUnique().HasFilter("\"ReplacedAtUtc\" IS NULL AND \"ConsumedAtUtc\" IS NULL");
    }
}
