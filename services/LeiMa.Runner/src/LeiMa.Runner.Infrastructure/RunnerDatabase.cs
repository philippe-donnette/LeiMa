using LeiMa.Runner.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LeiMa.Runner.Infrastructure;

/// <summary>Operations on the Runner database as a whole, used by the migrator and by the integration tests.</summary>
public static class RunnerDatabase
{
    /// <summary>The key of the PostgreSQL advisory lock that serialises migration runs; any fixed number that no other code uses.</summary>
    public const long MigrationLockKey = 7_540_217_031;

    /// <summary>
    /// Applies every pending EF Core migration, one run at a time: a session-level advisory lock is held for the whole run,
    /// so a second run waits and then finds nothing pending (ADR 0006). The pending list is read only after the lock is held.
    /// It never opens a transaction of its own (ADR 0005). The connection must reach PostgreSQL directly,
    /// not through a connection pooler in transaction mode, which cannot keep a session-level lock.
    /// </summary>
    /// <param name="services">The service provider built from <see cref="DependencyInjection.AddRunnerInfrastructure"/>.</param>
    /// <param name="logger">Receives what was applied.</param>
    /// <param name="cancellationToken">Cancels the migration.</param>
    /// <returns>A task that completes when the database is up to date.</returns>
    public static async Task MigrateAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(logger);

        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<RunnerDbContext>().Database;

        await using var lockConnection = new NpgsqlConnection(database.GetConnectionString());
        await lockConnection.OpenAsync(cancellationToken);
        await using (var acquire = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", lockConnection))
        {
            acquire.Parameters.AddWithValue("key", MigrationLockKey);
            await acquire.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            var pending = (await database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count == 0)
            {
                logger.LogInformation("The Runner database is up to date; nothing to apply.");
                return;
            }

            logger.LogInformation("Applying {Count} pending migration(s): {Migrations}", pending.Count, pending);
            await database.MigrateAsync(cancellationToken);
            logger.LogInformation("The Runner database is up to date.");
        }
        finally
        {
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", lockConnection);
            release.Parameters.AddWithValue("key", MigrationLockKey);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
