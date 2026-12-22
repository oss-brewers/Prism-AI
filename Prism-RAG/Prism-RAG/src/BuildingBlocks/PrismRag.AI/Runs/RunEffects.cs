using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.AI.Runs;

/// <summary>
/// The effect ledger on the platform's PostgreSQL (table <c>run_effects</c>): a key is recorded once, in a transaction of
/// its own, before the effect, so that a run recovered after a crash finds it whether or not the effect happened.
/// </summary>
/// <param name="scopes">Makes the scope each record is written in.</param>
/// <param name="clock">The clock of the record's times.</param>
internal sealed class PostgresRunEffectLedger(IServiceScopeFactory scopes, TimeProvider clock) : IRunEffectLedger
{
    /// <inheritdoc />
    public async ValueTask<bool> BeginAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        using (WorkspaceScope.Begin(run.Workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            var now = clock.GetUtcNow();
            var added = await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO run_effects (run_id, effect_key, workspace_id, started_at)
                VALUES ({run.Run.Value}, {key}, {run.Workspace.Value}, {now})
                ON CONFLICT (run_id, effect_key) DO NOTHING
                """,
                cancellationToken).ConfigureAwait(false);
            return added > 0;
        }
    }

    /// <inheritdoc />
    public async ValueTask CompleteAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        using (WorkspaceScope.Begin(run.Workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            var now = clock.GetUtcNow();
            await context.Database.ExecuteSqlAsync(
                $"UPDATE run_effects SET completed_at = {now} WHERE run_id = {run.Run.Value} AND effect_key = {key}",
                cancellationToken).ConfigureAwait(false);
        }
    }
}
