using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace GenSW.Infrastructure.Catalog;

public enum LicenseCohort
{
    Compatibility = 1,
    Pilot = 2,
}

public sealed record AccountLicense(Guid AccountId, int CatalogRevision, long Revision, string Status,
    IReadOnlyList<string> Modules)
{
    internal const int PilotCatalogRevision = 1;
    private static readonly IReadOnlyList<string> ExistingModules = Array.AsReadOnly(new[]
    {
        "animais", "estoque", "financeiro", "pessoas", "producao-animal", "produtos",
        "propriedades", "reproducao", "taxonomia", "transformacoes",
    });
    private static readonly IReadOnlyList<string> Animals = Array.AsReadOnly(new[] { "animais" });

    [JsonIgnore]
    public bool IsCompatible => Status == "compatibility";

    [JsonIgnore]
    public bool HasAnimals => Modules.Contains("animais", StringComparer.Ordinal);

    public static AccountLicense From(CatalogAccount account)
    {
        var (status, modules) = account switch
        {
            { LicenseCohort: LicenseCohort.Compatibility } => ("compatibility", ExistingModules),
            { LicenseCohort: LicenseCohort.Pilot, LicenseCatalogRevision: PilotCatalogRevision, AnimalsGranted: true }
                => ("active", Animals),
            { LicenseCohort: LicenseCohort.Pilot, LicenseCatalogRevision: PilotCatalogRevision, LicenseRevision: 1 }
                => ("pending", Array.Empty<string>()),
            { LicenseCohort: LicenseCohort.Pilot, LicenseCatalogRevision: PilotCatalogRevision }
                => ("revoked", Array.Empty<string>()),
            _ => ("unavailable", Array.Empty<string>()),
        };
        return new(account.Id, account.LicenseCatalogRevision, account.LicenseRevision, status, modules);
    }
}

public enum LicenseChangeResult
{
    Applied = 1,
    Unchanged,
    RevisionConflict,
    Ineligible,
}

public sealed class CatalogLicenseAudit
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid OperatorId { get; set; }
    public int CatalogRevision { get; set; }
    public long Revision { get; set; }
    public long ExpectedRevision { get; set; }
    public bool AnimalsRequested { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public LicenseChangeResult Result { get; set; }
}

public sealed class CatalogLicenses(CatalogDbContext catalog, CatalogBindings bindings, TimeProvider clock)
{
    public async Task<(AccountLicense License, LicenseChangeResult Result)?> SetAnimalsAsync(
        Guid accountId, Guid operatorId, long expectedRevision, bool granted, CancellationToken ct)
    {
        await using var transaction = await catalog.Database.BeginTransactionAsync(bindings.TransactionIsolation, ct);
        if (!await bindings.LockAccountAsync(accountId, ct))
            return null;

        var account = await catalog.Accounts.SingleAsync(row => row.Id == accountId, ct);
        var result = account switch
        {
            { LicenseCohort: not LicenseCohort.Pilot } or { LicenseCatalogRevision: not AccountLicense.PilotCatalogRevision }
                => LicenseChangeResult.Ineligible,
            _ when account.LicenseRevision != expectedRevision &&
                !(account.AnimalsGranted == granted && account.LicenseRevision - 1 == expectedRevision)
                => LicenseChangeResult.RevisionConflict,
            _ when account.AnimalsGranted == granted => LicenseChangeResult.Unchanged,
            _ => LicenseChangeResult.Applied,
        };
        if (result == LicenseChangeResult.Applied)
        {
            account.AnimalsGranted = granted;
            account.LicenseRevision++;
        }

        catalog.LicenseAudits.Add(new()
        {
            Id = Guid.NewGuid(), AccountId = accountId, OperatorId = operatorId,
            CatalogRevision = account.LicenseCatalogRevision, Revision = account.LicenseRevision,
            ExpectedRevision = expectedRevision, AnimalsRequested = granted,
            OccurredAtUtc = clock.GetUtcNow(), Result = result,
        });
        await catalog.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (AccountLicense.From(account), result);
    }
}
