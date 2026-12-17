using System.Text.RegularExpressions;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

/// <summary>
/// Word-shingle similarity used for duplicate detection (against existing posts) and copy detection (against sources).
/// </summary>
public static partial class TextSimilarity
{
    public static HashSet<ulong> Shingles(string text, int size)
    {
        var words = Words(text);
        var result = new HashSet<ulong>();
        for (var i = 0; i + size <= words.Count; i++)
        {
            //FNV-1a over the words of the window
            var hash = 14695981039346656037UL;
            for (var j = i; j < i + size; j++)
            {
                foreach (var ch in words[j])
                {
                    hash ^= ch;
                    hash *= 1099511628211UL;
                }
                hash ^= ' ';
                hash *= 1099511628211UL;
            }
            result.Add(hash);
        }

        return result;
    }

    /// <summary>Share of <paramref name="candidate"/>'s shingles that also appear in <paramref name="other"/> (0-1)</summary>
    public static double Containment(HashSet<ulong> candidate, HashSet<ulong> other)
    {
        if (candidate.Count == 0 || other.Count == 0)
            return 0;

        var common = candidate.Count(other.Contains);
        return (double)common / candidate.Count;
    }

    /// <summary>Jaccard similarity of the significant words of two titles (0-1)</summary>
    public static double TitleSimilarity(string a, string b)
    {
        var wa = Words(a).Where(w => w.Length > 2 && !StopWords.Contains(w)).ToHashSet();
        var wb = Words(b).Where(w => w.Length > 2 && !StopWords.Contains(w)).ToHashSet();
        if (wa.Count == 0 || wb.Count == 0)
            return 0;

        return (double)wa.Intersect(wb).Count() / wa.Union(wb).Count();
    }

    public static string Fingerprint(string title)
    {
        var words = Words(title).Where(w => w.Length > 2 && !StopWords.Contains(w)).Select(Stem).Distinct().OrderBy(w => w);
        var key = string.Join("-", words);
        return key.Length > 200 ? key[..200] : key;
    }

    public static List<string> Words(string text) =>
        WordRegex().Matches((text ?? string.Empty).ToLowerInvariant()).Select(m => m.Value).ToList();

    public static int WordCount(string text) => WordRegex().Matches(text ?? string.Empty).Count;

    /// <summary>Occurrences of a phrase per 100 words</summary>
    public static double KeywordDensity(string text, string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
            return 0;

        var words = WordCount(text);
        if (words == 0)
            return 0;

        var count = Regex.Matches(text.ToLowerInvariant(), $@"\b{Regex.Escape(phrase.Trim().ToLowerInvariant())}\b").Count;
        return count * 100.0 * Math.Max(1, WordCount(phrase)) / words;
    }

    private static string Stem(string w) => w.EndsWith("ies") ? w[..^3] + "y" : w.EndsWith("es") && w.Length > 4 ? w[..^2] : w.EndsWith('s') && w.Length > 3 ? w[..^1] : w;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "your", "you", "how", "what", "why", "best", "guide", "tips", "are", "from", "that", "this",
        "into", "about", "vs", "versus", "2024", "2025", "2026", "2027", "new", "top", "can", "should", "when", "which", "who"
    };

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:'[\p{L}]+)?")]
    private static partial Regex WordRegex();
}
