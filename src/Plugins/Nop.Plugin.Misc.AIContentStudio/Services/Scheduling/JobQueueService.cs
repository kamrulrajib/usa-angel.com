using System.Text.Json;
using Nop.Core;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;

public class JobPayload
{
    public int TopicId { get; set; }
    public int SlotId { get; set; }
    public int ArticleId { get; set; }
    public int CategoryId { get; set; }
    public int Count { get; set; }
    public ContentType ContentType { get; set; }
    public int CustomerId { get; set; }
    public string Instructions { get; set; }
    /// <summary>A person chose to publish an article that failed a check</summary>
    public bool OverrideHold { get; set; }
}

/// <summary>Durable, database-backed job queue shared by every web server in the farm</summary>
public class JobQueueService
{
    /// <summary>Priority given to jobs an editor starts from the admin; these run even while automation is paused</summary>
    public const int ManualPriority = 100;

    private readonly IRepository<AicsJob> _jobRepository;

    public JobQueueService(IRepository<AicsJob> jobRepository)
    {
        _jobRepository = jobRepository;
    }

    public async Task<AicsJob> EnqueueAsync(JobType type, JobPayload payload, string dedupKey = null, DateTime? runAfterUtc = null,
        int priority = 0, int maxAttempts = 3)
    {
        if (!string.IsNullOrEmpty(dedupKey))
        {
            var active = await _jobRepository.Table.FirstOrDefaultAsync(j => j.DedupKey == dedupKey
                && (j.StatusId == (int)JobStatus.Queued || j.StatusId == (int)JobStatus.Running));
            if (active is not null)
                return active;
        }

        var job = new AicsJob
        {
            JobType = type,
            Status = JobStatus.Queued,
            PayloadJson = JsonSerializer.Serialize(payload ?? new JobPayload()),
            DedupKey = dedupKey,
            Priority = priority,
            MaxAttempts = Math.Max(1, maxAttempts),
            RunAfterUtc = runAfterUtc ?? DateTime.UtcNow,
            ArticleId = payload?.ArticleId ?? 0,
            CreatedOnUtc = DateTime.UtcNow
        };
        await _jobRepository.InsertAsync(job, false);
        return job;
    }

    public static JobPayload ReadPayload(AicsJob job) =>
        string.IsNullOrEmpty(job.PayloadJson) ? new JobPayload() : JsonSerializer.Deserialize<JobPayload>(job.PayloadJson) ?? new JobPayload();

    /// <summary>Claims the next due job for this worker, or returns null</summary>
    public async Task<AicsJob> LeaseNextAsync(string workerId, TimeSpan lease, int minPriority = int.MinValue)
    {
        var now = DateTime.UtcNow;
        var candidates = await _jobRepository.Table
            .Where(j => j.StatusId == (int)JobStatus.Queued && j.RunAfterUtc <= now && j.Priority >= minPriority)
            .OrderByDescending(j => j.Priority).ThenBy(j => j.Id)
            .Select(j => j.Id)
            .Take(5)
            .ToListAsync();

        foreach (var id in candidates)
        {
            if (await JobLeaseHelper.TryClaimAsync(_jobRepository.Table, id, workerId, now.Add(lease)))
                return await _jobRepository.GetByIdAsync(id);
        }

        return null;
    }

    public Task RenewLeaseAsync(AicsJob job, string workerId, TimeSpan lease) =>
        JobLeaseHelper.RenewAsync(_jobRepository.Table, job.Id, workerId, DateTime.UtcNow.Add(lease));

    /// <summary>Takes a named lock shared by all servers (creates its sentinel row on first use)</summary>
    public async Task<bool> TryAcquireLockAsync(string lockKey, string workerId, TimeSpan duration)
    {
        var sentinels = _jobRepository.Table.Where(j => j.DedupKey == lockKey && j.StatusId == (int)JobStatus.Cancelled);
        if (!await sentinels.AnyAsync())
        {
            await _jobRepository.InsertAsync(new AicsJob
            {
                DedupKey = lockKey,
                Status = JobStatus.Cancelled,
                JobType = JobType.DiscoverTopics,
                PayloadJson = "{}",
                LastError = "Lock row used by the scheduler; not a real job",
                RunAfterUtc = DateTime.UtcNow,
                CreatedOnUtc = DateTime.UtcNow
            }, false);
        }

        //if two servers created the row at the same moment, everyone uses the oldest one
        var sentinelId = await sentinels.OrderBy(j => j.Id).Select(j => j.Id).FirstOrDefaultAsync();
        return sentinelId > 0 && await JobLeaseHelper.TryAcquireLockAsync(_jobRepository.Table, sentinelId, workerId, DateTime.UtcNow.Add(duration));
    }

    public Task<int> RecoverExpiredAsync() => JobLeaseHelper.RecoverExpiredAsync(_jobRepository.Table);

    public async Task CompleteAsync(AicsJob job)
    {
        job.Status = JobStatus.Succeeded;
        job.CompletedOnUtc = DateTime.UtcNow;
        job.LockedBy = null;
        job.LockedUntilUtc = null;
        job.LastError = null;
        await _jobRepository.UpdateAsync(job, false);
    }

    /// <summary>Schedules a retry with exponential backoff, or moves the job to the dead-letter state</summary>
    public async Task FailAsync(AicsJob job, string error, bool retryable)
    {
        job.LastError = error?.Length > 4000 ? error[..4000] : error;
        job.LockedBy = null;
        job.LockedUntilUtc = null;

        if (retryable && job.Attempts < job.MaxAttempts)
        {
            job.Status = JobStatus.Queued;
            job.RunAfterUtc = DateTime.UtcNow.AddMinutes(Math.Pow(4, job.Attempts));
        }
        else
        {
            job.Status = retryable ? JobStatus.DeadLetter : JobStatus.Failed;
            job.CompletedOnUtc = DateTime.UtcNow;
        }

        await _jobRepository.UpdateAsync(job, false);
    }

    public async Task<bool> RetryAsync(int jobId)
    {
        var job = await _jobRepository.GetByIdAsync(jobId);
        if (job is null || job.Status is JobStatus.Queued or JobStatus.Running)
            return false;

        job.Status = JobStatus.Queued;
        job.Attempts = 0;
        job.RunAfterUtc = DateTime.UtcNow;
        job.CompletedOnUtc = null;
        await _jobRepository.UpdateAsync(job, false);
        return true;
    }

    public async Task<bool> CancelAsync(int jobId)
    {
        var job = await _jobRepository.GetByIdAsync(jobId);
        if (job is null || job.Status != JobStatus.Queued)
            return false;

        job.Status = JobStatus.Cancelled;
        job.CompletedOnUtc = DateTime.UtcNow;
        await _jobRepository.UpdateAsync(job, false);
        return true;
    }

    public async Task<IPagedList<AicsJob>> SearchAsync(JobStatus? status, int pageIndex, int pageSize)
    {
        var query = _jobRepository.Table.Where(j => j.DedupKey == null || !j.DedupKey.StartsWith("lock:"));
        if (status.HasValue)
            query = query.Where(j => j.StatusId == (int)status.Value);
        return await query.OrderByDescending(j => j.Id).ToPagedListAsync(pageIndex, pageSize);
    }

    public async Task<Dictionary<JobStatus, int>> CountByStatusAsync()
    {
        var rows = await _jobRepository.Table.GroupBy(j => j.StatusId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        return rows.ToDictionary(r => (JobStatus)r.Key, r => r.Count);
    }

    public async Task<int> PurgeCompletedAsync(int days)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(7, days));
        return await _jobRepository.DeleteAsync(j => j.CompletedOnUtc != null && j.CompletedOnUtc < cutoff && (j.StatusId == (int)JobStatus.Succeeded || j.StatusId == (int)JobStatus.Cancelled));
    }
}
