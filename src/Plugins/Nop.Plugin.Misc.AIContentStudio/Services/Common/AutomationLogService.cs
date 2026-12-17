using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Services.Logging;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Common;

/// <summary>
/// Writes the studio's own activity log, and copies warnings and errors to the nopCommerce system log
/// so they show up where the team already looks.
/// </summary>
public class AutomationLogService
{
    private readonly ILogger _logger;
    private readonly IRepository<AicsAutomationLog> _logRepository;
    private readonly IRepository<AicsApproval> _approvalRepository;

    public AutomationLogService(ILogger logger,
        IRepository<AicsAutomationLog> logRepository,
        IRepository<AicsApproval> approvalRepository)
    {
        _logger = logger;
        _logRepository = logRepository;
        _approvalRepository = approvalRepository;
    }

    public async Task LogAsync(LogLevelType level, string category, string message, string details = null, int articleId = 0, int jobId = 0)
    {
        try
        {
            await _logRepository.InsertAsync(new AicsAutomationLog
            {
                Level = level,
                Category = Truncate(category, 100),
                Message = Truncate(message, 1000),
                Details = details,
                ArticleId = articleId,
                JobId = jobId,
                CreatedOnUtc = DateTime.UtcNow
            }, false);

            var systemMessage = $"AI Content Studio [{category}]: {message}";
            if (level == LogLevelType.Warning)
                await _logger.WarningAsync(systemMessage);
            else if (level >= LogLevelType.Error)
                await _logger.InsertLogAsync(Nop.Core.Domain.Logging.LogLevel.Error, systemMessage, details ?? string.Empty);
        }
        catch
        {
            //logging must never take a job down
        }
    }

    public Task InfoAsync(string category, string message, int articleId = 0, int jobId = 0) =>
        LogAsync(LogLevelType.Info, category, message, null, articleId, jobId);

    public Task WarningAsync(string category, string message, string details = null, int articleId = 0, int jobId = 0) =>
        LogAsync(LogLevelType.Warning, category, message, details, articleId, jobId);

    public Task ErrorAsync(string category, string message, Exception exception = null, int articleId = 0, int jobId = 0) =>
        LogAsync(LogLevelType.Error, category, message, exception?.ToString(), articleId, jobId);

    /// <summary>Records an editorial decision in the approval / audit history</summary>
    public async Task AuditAsync(string entityName, int entityId, ApprovalAction action, int customerId, string comment = null)
    {
        await _approvalRepository.InsertAsync(new AicsApproval
        {
            EntityName = entityName,
            EntityId = entityId,
            Action = action,
            CustomerId = customerId,
            Comment = Truncate(comment, 2000),
            CreatedOnUtc = DateTime.UtcNow
        }, false);
    }

    public async Task<int> PurgeAsync(int retentionDays)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(7, retentionDays));
        return await _logRepository.DeleteAsync(l => l.CreatedOnUtc < cutoff);
    }

    public static string Truncate(string value, int max) =>
        string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
}
