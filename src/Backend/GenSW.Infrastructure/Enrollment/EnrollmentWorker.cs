using GenSW.Infrastructure.Accounts;
using GenSW.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GenSW.Infrastructure.Enrollment;

public sealed class EnrollmentWorker(
    IServiceScopeFactory scopes, EnrollmentCode codes, EnrollmentDelivery delivery,
    TimeProvider clock, ILogger<EnrollmentWorker> logger) : BackgroundService
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Resolve the key and validate delivery before enabling the pilot endpoints.
        _ = codes;
        delivery.VerifyConfiguration();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            try
            {
                await PollAsync(stoppingToken);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Enrollment queue could not be processed. The next poll will retry.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PollAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var now = clock.GetUtcNow();
        var cutoff = now.Subtract(EnrollmentService.EnrollmentLifetime);
        await catalog.Enrollments.Where(row => row.AccountId == null && row.CreatedAtUtc < cutoff)
            .ExecuteDeleteAsync(ct);
        var due = await catalog.Enrollments.Where(row => row.RetryAtUtc <= now)
            .OrderBy(row => row.RetryAtUtc).Take(8).Select(row => row.Id).ToListAsync(ct);
        foreach (var id in due)
            await ProvisionAsync(catalog, id, ct);
    }

    private async Task ProvisionAsync(CatalogDbContext catalog, Guid id, CancellationToken ct)
    {
        // A session lock spans catalog updates and non-transactional resource creation.
        // A dedicated, non-pooled connection releases it even if the process exits mid-step.
        var connectionString = new NpgsqlConnectionStringBuilder(catalog.Database.GetConnectionString())
        {
            Pooling = false,
        };
        await using var lease = new NpgsqlConnection(connectionString.ConnectionString);
        await lease.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT pg_try_advisory_lock(hashtextextended(@id, 58202))", lease);
        command.Parameters.AddWithValue("id", id.ToString("N"));
        if (await command.ExecuteScalarAsync(ct) is not true)
            return;

        var now = clock.GetUtcNow();
        var enrollment = await catalog.Enrollments.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == id && row.RetryAtUtc <= now, ct);
        if (enrollment is not { AccountId: Guid accountId, BindingId: Guid bindingId, CodeConsumedAtUtc: not null })
            return;

        var attempt = Math.Min(enrollment.ProvisioningAttempts + 1, 1_000_000);
        var stage = "starting";
        await catalog.Enrollments.Where(row => row.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProvisioningAttempts, attempt)
                .SetProperty(row => row.ProvisioningStage, stage), ct);
        try
        {
            await using var workerScope = scopes.CreateAsyncScope();
            await workerScope.ServiceProvider.GetRequiredService<AccountProvisioner>().ProvisionAsync(
                accountId, bindingId, async (nextStage, token) =>
                {
                    // Check the lease before every provisioning step advances.
                    await using var heartbeat = new NpgsqlCommand("SELECT 1", lease);
                    await heartbeat.ExecuteScalarAsync(token);
                    stage = nextStage;
                    await catalog.Enrollments.Where(row => row.Id == id)
                        .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProvisioningStage, stage), token);
                }, ct);
            await catalog.Enrollments.Where(row => row.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProvisioningStage, "active")
                    .SetProperty(row => row.RetryAtUtc, (DateTimeOffset?)null), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Enrollment {EnrollmentId} provisioning stopped at {Stage}. Attempt {Attempt} will be retried.",
                id, stage, attempt);
            var retryAt = clock.GetUtcNow().AddSeconds(Math.Min(300, 5 * (1 << Math.Min(attempt - 1, 6))));
            await catalog.Enrollments.Where(row => row.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProvisioningStage, "retry:" + stage)
                    .SetProperty(row => row.RetryAtUtc, retryAt), ct);
        }
    }
}
