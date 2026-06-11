using Ledger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Infrastructure.Messaging;

/// <summary>A row claimed for publishing: just what the publisher needs.</summary>
public sealed record OutboxClaimRow(Guid Id, string Type, string Payload);

/// <summary>
/// Data access for the outbox dispatch loop. <see cref="ClaimBatchAsync"/> leases a batch with
/// <c>FOR UPDATE SKIP LOCKED</c> (parallel dispatchers never grab the same row); finalize marks a row
/// published or schedules a backoff retry. Each method is a single self-committing statement.
/// </summary>
internal sealed class OutboxStore(LedgerDbContext db)
{
    public async Task<IReadOnlyList<OutboxClaimRow>> ClaimBatchAsync(
        Guid lockToken, int batchSize, TimeSpan lease, CancellationToken ct = default)
    {
        var leaseSeconds = lease.TotalSeconds;

        // Lease due, unleased, unpublished rows. The lease (locked_until) uses the DB clock and protects against a
        // crashed worker; locked_by stamps the owner so finalizing cannot touch a row a later dispatcher re-claimed.
        return await db.Database.SqlQuery<OutboxClaimRow>(
            $"""
             UPDATE outbox_messages SET locked_until = now() + make_interval(secs => {leaseSeconds}), locked_by = {lockToken}
             WHERE id IN (
                 SELECT id FROM outbox_messages
                 WHERE processed_at IS NULL
                   AND next_attempt_at <= now()
                   AND (locked_until IS NULL OR locked_until < now())
                 ORDER BY occurred_at
                 FOR UPDATE SKIP LOCKED
                 LIMIT {batchSize}
             )
             RETURNING id AS "Id", type AS "Type", payload AS "Payload"
             """).ToListAsync(ct);
    }

    public Task MarkProcessedAsync(Guid id, Guid lockToken, CancellationToken ct = default)
        => db.Database.ExecuteSqlAsync(
            $"UPDATE outbox_messages SET processed_at = now(), locked_until = NULL, locked_by = NULL WHERE id = {id} AND locked_by = {lockToken}", ct);

    public Task MarkFailedAsync(Guid id, Guid lockToken, string error, CancellationToken ct = default)
        => db.Database.ExecuteSqlAsync(
            $"""
             UPDATE outbox_messages
             SET attempt_count = attempt_count + 1,
                 next_attempt_at = now() + make_interval(secs => least(300, power(2, attempt_count + 1))),
                 last_error = {error},
                 locked_until = NULL,
                 locked_by = NULL
             WHERE id = {id} AND locked_by = {lockToken}
             """, ct);
}
