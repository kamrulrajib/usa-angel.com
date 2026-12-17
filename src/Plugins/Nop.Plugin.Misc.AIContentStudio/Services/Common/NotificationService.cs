using System.Net;
using Nop.Core.Domain.Messages;
using Nop.Services.Messages;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Common;

/// <summary>Sends studio notifications through nopCommerce's own email queue and default email account</summary>
public class NotificationService
{
    private readonly EmailAccountSettings _emailAccountSettings;
    private readonly IEmailAccountService _emailAccountService;
    private readonly IQueuedEmailService _queuedEmailService;

    public NotificationService(EmailAccountSettings emailAccountSettings,
        IEmailAccountService emailAccountService,
        IQueuedEmailService queuedEmailService)
    {
        _emailAccountSettings = emailAccountSettings;
        _emailAccountService = emailAccountService;
        _queuedEmailService = queuedEmailService;
    }

    public async Task SendAsync(AiContentStudioSettings settings, string subject, string message)
    {
        var recipients = (settings.NotificationEmails ?? string.Empty)
            .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (recipients.Length == 0)
            return;

        var account = await _emailAccountService.GetEmailAccountByIdAsync(_emailAccountSettings.DefaultEmailAccountId)
                      ?? (await _emailAccountService.GetAllEmailAccountsAsync()).FirstOrDefault();
        if (account is null)
            return;

        foreach (var to in recipients)
        {
            await _queuedEmailService.InsertQueuedEmailAsync(new QueuedEmail
            {
                Priority = QueuedEmailPriority.High,
                From = account.Email,
                FromName = account.DisplayName,
                To = to,
                Subject = $"[USA Angel AI Content Studio] {subject}",
                Body = $"<p>{WebUtility.HtmlEncode(message).Replace("\n", "<br/>")}</p><p><small>Sent by the AI Content Studio plugin. Manage notifications in Admin &gt; AI Content Studio &gt; Settings.</small></p>",
                CreatedOnUtc = DateTime.UtcNow,
                EmailAccountId = account.Id
            });
        }
    }

    public Task CriticalAsync(AiContentStudioSettings settings, string subject, string message) =>
        settings.NotifyOnCriticalFailure ? SendAsync(settings, subject, message) : Task.CompletedTask;

    public Task PendingReviewAsync(AiContentStudioSettings settings, string title, string reason) =>
        settings.NotifyOnPendingReview
            ? SendAsync(settings, $"Article waiting for review: {title}", $"\"{title}\" is waiting for review.\n{reason}")
            : Task.CompletedTask;
}
