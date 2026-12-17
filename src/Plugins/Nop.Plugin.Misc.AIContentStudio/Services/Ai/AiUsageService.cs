using System.Globalization;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Ai;

/// <summary>Records every AI call and enforces the daily, monthly and per-article spending limits</summary>
public class AiUsageService
{
    private readonly IRepository<AicsAiUsage> _usageRepository;

    public AiUsageService(IRepository<AicsAiUsage> usageRepository)
    {
        _usageRepository = usageRepository;
    }

    public async Task<AicsAiUsage> RecordAsync(AiContentStudioSettings settings, AiProviderType provider, string model, AiTask task,
        int inputTokens, int outputTokens, int images, int durationMs, bool success, string error, int articleId, int jobId)
    {
        var usage = new AicsAiUsage
        {
            Provider = provider,
            Model = model,
            Task = task,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            ImageCount = images,
            DurationMs = durationMs,
            Success = success,
            Error = error?.Length > 1000 ? error[..1000] : error,
            ArticleId = articleId,
            JobId = jobId,
            EstimatedCostUsd = EstimateCost(settings, model, inputTokens, outputTokens, images),
            CreatedOnUtc = DateTime.UtcNow
        };
        await _usageRepository.InsertAsync(usage, false);
        return usage;
    }

    public static decimal EstimateCost(AiContentStudioSettings settings, string model, int inputTokens, int outputTokens, int images)
    {
        var (input, output, image) = GetPrice(settings, model);
        return inputTokens / 1_000_000m * input + outputTokens / 1_000_000m * output + images * image;
    }

    /// <summary>Price per 1M input tokens, per 1M output tokens and per image, from the editable price list</summary>
    public static (decimal Input, decimal Output, decimal Image) GetPrice(AiContentStudioSettings settings, string model)
    {
        if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(settings.ModelPricing))
            return (0, 0, 0);

        foreach (var line in settings.ModelPricing.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2 || !parts[0].Trim().Equals(model, StringComparison.OrdinalIgnoreCase))
                continue;

            var numbers = parts[1].Split(',').Select(p => decimal.TryParse(p.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0m).ToArray();
            return (numbers.ElementAtOrDefault(0), numbers.ElementAtOrDefault(1), numbers.ElementAtOrDefault(2));
        }

        return (0, 0, 0);
    }

    public async Task<decimal> GetSpendAsync(DateTime fromUtc, DateTime? toUtc = null)
    {
        var to = toUtc ?? DateTime.MaxValue;
        var query = _usageRepository.Table.Where(u => u.CreatedOnUtc >= fromUtc && u.CreatedOnUtc < to);
        return await query.SumAsync(u => (decimal?)u.EstimatedCostUsd) ?? 0m;
    }

    public async Task<decimal> GetArticleSpendAsync(int articleId) =>
        await _usageRepository.Table.Where(u => u.ArticleId == articleId).SumAsync(u => (decimal?)u.EstimatedCostUsd) ?? 0m;

    /// <summary>Throws when any configured spending limit is already reached</summary>
    public async Task EnsureWithinBudgetAsync(AiContentStudioSettings settings, int articleId)
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        if (settings.MonthlyBudgetUsd > 0)
        {
            var month = await GetSpendAsync(monthStart);
            if (month >= settings.MonthlyBudgetUsd)
                throw new BudgetExceededException($"Monthly AI budget reached (${month:0.00} of ${settings.MonthlyBudgetUsd:0.00})");
        }

        if (settings.DailyBudgetUsd > 0)
        {
            var day = await GetSpendAsync(now.Date);
            if (day >= settings.DailyBudgetUsd)
                throw new BudgetExceededException($"Daily AI budget reached (${day:0.00} of ${settings.DailyBudgetUsd:0.00})");
        }

        if (articleId > 0 && settings.MaxCostPerArticleUsd > 0)
        {
            var article = await GetArticleSpendAsync(articleId);
            if (article >= settings.MaxCostPerArticleUsd)
                throw new BudgetExceededException($"Per-article AI budget reached (${article:0.00} of ${settings.MaxCostPerArticleUsd:0.00})");
        }
    }
}
