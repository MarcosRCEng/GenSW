using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GenSW.Infrastructure.Catalog;

public sealed class CatalogEnrollment
{
    public Guid Id { get; set; }
    public Guid? RequestId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? PasswordHash { get; set; }
    public byte[]? CodeDigest { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset CodeIssuedAtUtc { get; set; }
    public DateTimeOffset CodeExpiresAtUtc { get; set; }
    public DateTimeOffset? CodeConsumedAtUtc { get; set; }
    public int FailedAttempts { get; set; }
    public int Resends { get; set; }
    public Guid? AccountId { get; set; }
    public Guid? BindingId { get; set; }
    public string? ProvisioningStage { get; set; }
    public int ProvisioningAttempts { get; set; }
    public DateTimeOffset? RetryAtUtc { get; set; }
}

internal sealed class CatalogEnrollmentConfiguration : IEntityTypeConfiguration<CatalogEnrollment>
{
    public void Configure(EntityTypeBuilder<CatalogEnrollment> enrollment)
    {
        enrollment.ToTable("CatalogEnrollments", table =>
        {
            table.HasCheckConstraint("CK_CatalogEnrollments_Digest", "length(\"CodeDigest\") = 32");
            table.HasCheckConstraint("CK_CatalogEnrollments_Reservation", """
                ("AccountId" IS NULL AND "BindingId" IS NULL)
                OR ("AccountId" IS NOT NULL AND "BindingId" IS NOT NULL
                    AND "CodeConsumedAtUtc" IS NOT NULL AND "CodeDigest" IS NULL AND "PasswordHash" IS NULL)
                """.ReplaceLineEndings("\n"));
        });
        enrollment.Property(row => row.Email).HasMaxLength(254);
        enrollment.Property(row => row.NormalizedEmail).HasMaxLength(256);
        enrollment.Property(row => row.DisplayName).HasMaxLength(200);
        enrollment.Property(row => row.ProvisioningStage).HasMaxLength(80);
        enrollment.HasIndex(row => new { row.NormalizedEmail, row.CreatedAtUtc });
        enrollment.HasIndex(row => new { row.NormalizedEmail, row.RequestId }).IsUnique();
        enrollment.HasIndex(row => row.AccountId).IsUnique();
        enrollment.HasIndex(row => row.RetryAtUtc).HasFilter("\"RetryAtUtc\" IS NOT NULL");
        enrollment.HasOne<CatalogAccount>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Restrict);
        enrollment.HasOne<CatalogBinding>().WithMany().HasForeignKey(row => row.BindingId).OnDelete(DeleteBehavior.Restrict);
    }
}
