using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Services.Media;
using SkiaSharp;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Images;

/// <summary>
/// Generates featured images, crops them to the configured size, compresses them to WebP and stores them
/// as new nopCommerce pictures. Product pictures are never modified.
/// </summary>
public class ImageService
{
    private readonly AiService _aiService;
    private readonly IPictureService _pictureService;

    public ImageService(AiService aiService, IPictureService pictureService)
    {
        _aiService = aiService;
        _pictureService = pictureService;
    }

    public async Task<int> GenerateFeaturedImageAsync(AiContentStudioSettings settings, AicsArticle article, int jobId, CancellationToken ct)
    {
        var prompt = ContentPrompts.ImagePrompt(article.ImagePrompt, article.Title, settings);
        var image = await _aiService.GenerateImageAsync(new AiImageRequest
        {
            Prompt = prompt,
            Width = settings.ImageWidth,
            Height = settings.ImageHeight,
            ArticleId = article.Id,
            JobId = jobId
        }, settings, ct);

        var optimized = Optimize(image.Bytes, settings.ImageWidth, settings.ImageHeight, settings.ImageQuality);
        var seoName = HtmlContentProcessor.Slugify(article.Slug ?? article.Title);
        var alt = string.IsNullOrWhiteSpace(article.FeaturedImageAlt) ? article.Title : article.FeaturedImageAlt;

        var picture = await _pictureService.InsertPictureAsync(optimized, "image/webp", seoName, alt, article.Title);
        return picture.Id;
    }

    /// <summary>Center-crops to the target aspect ratio, resizes, and encodes as WebP</summary>
    public static byte[] Optimize(byte[] source, int width, int height, int quality)
    {
        using var original = SKBitmap.Decode(source) ?? throw new InvalidOperationException("The generated image could not be decoded");

        var targetRatio = (float)width / height;
        var sourceRatio = (float)original.Width / original.Height;
        SKRectI crop;
        if (sourceRatio > targetRatio)
        {
            var cropWidth = (int)(original.Height * targetRatio);
            crop = SKRectI.Create((original.Width - cropWidth) / 2, 0, cropWidth, original.Height);
        }
        else
        {
            var cropHeight = (int)(original.Width / targetRatio);
            crop = SKRectI.Create(0, (original.Height - cropHeight) / 2, original.Width, cropHeight);
        }

        using var cropped = new SKBitmap(crop.Width, crop.Height);
        original.ExtractSubset(cropped, crop);

        var outWidth = Math.Min(width, crop.Width);
        var outHeight = (int)(outWidth / targetRatio);
        using var resized = cropped.Resize(new SKImageInfo(outWidth, outHeight), new SKSamplingOptions(SKCubicResampler.Mitchell))
                            ?? throw new InvalidOperationException("The image could not be resized");
        using var image = SKImage.FromBitmap(resized);
        using var data = image.Encode(SKEncodedImageFormat.Webp, Math.Clamp(quality, 40, 100));
        return data.ToArray();
    }
}
