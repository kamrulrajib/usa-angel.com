using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Ai;

/// <summary>
/// One AI vendor. Add a new vendor by implementing this interface and registering it in NopStartup;
/// the router picks providers by <see cref="Type"/>.
/// </summary>
public interface IAiProvider
{
    AiProviderType Type { get; }

    bool IsConfigured(AiContentStudioSettings settings);

    string GetTextModel(AiContentStudioSettings settings, bool fast);

    string GetImageModel(AiContentStudioSettings settings);

    Task<AiTextResult> GenerateTextAsync(AiTextRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken);

    Task<AiImageResult> GenerateImageAsync(AiImageRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken);
}
