using LinqToDB;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;

/// <summary>
/// Atomic, provider-neutral job claiming (one UPDATE ... WHERE Status = Queued). Kept in its own file because
/// the LinqToDB namespace clashes with nopCommerce's async LINQ extensions.
/// </summary>
internal static class JobLeaseHelper
{
    /// <summary>Returns true if this worker won the job</summary>
    public static async Task<bool> TryClaimAsync(IQueryable<AicsJob> table, int jobId, string workerId, DateTime lockedUntilUtc)
    {
        var now = DateTime.UtcNow;
        var updated = await table
            .Where(j => j.Id == jobId && j.StatusId == (int)JobStatus.Queued)
            .Set(j => j.StatusId, (int)JobStatus.Running)
            .Set(j => j.LockedBy, workerId)
            .Set(j => j.LockedUntilUtc, lockedUntilUtc)
            .Set(j => j.StartedOnUtc, now)
            .Set(j => j.Attempts, j => j.Attempts + 1)
            .UpdateAsync();
        return updated == 1;
    }

    /// <summary>Extends the lease of a long-running job so another server does not take it over</summary>
    public static Task<int> RenewAsync(IQueryable<AicsJob> table, int jobId, string workerId, DateTime lockedUntilUtc) =>
        table.Where(j => j.Id == jobId && j.LockedBy == workerId && j.StatusId == (int)JobStatus.Running)
            .Set(j => j.LockedUntilUtc, lockedUntilUtc)
            .UpdateAsync();

    /// <summary>Puts jobs whose worker died (app pool recycle, server restart) back in the queue</summary>
    public static Task<int> RecoverExpiredAsync(IQueryable<AicsJob> table)
    {
        var now = DateTime.UtcNow;
        return table.Where(j => j.StatusId == (int)JobStatus.Running && j.LockedUntilUtc < now)
            .Set(j => j.StatusId, (int)JobStatus.Queued)
            .Set(j => j.LockedBy, (string)null)
            .Set(j => j.LockedUntilUtc, (DateTime?)null)
            .Set(j => j.RunAfterUtc, now)
            .Set(j => j.LastError, "Recovered after the worker stopped unexpectedly")
            .UpdateAsync();
    }

    /// <summary>
    /// Cluster-wide mutex using a sentinel row: true if this worker now holds <paramref name="lockKey"/> until <paramref name="untilUtc"/>
    /// </summary>
    public static async Task<bool> TryAcquireLockAsync(IQueryable<AicsJob> table, int sentinelId, string workerId, DateTime untilUtc)
    {
        var now = DateTime.UtcNow;
        var updated = await table
            .Where(j => j.Id == sentinelId && (j.LockedUntilUtc == null || j.LockedUntilUtc < now || j.LockedBy == workerId))
            .Set(j => j.LockedBy, workerId)
            .Set(j => j.LockedUntilUtc, untilUtc)
            .UpdateAsync();
        return updated == 1;
    }
}
