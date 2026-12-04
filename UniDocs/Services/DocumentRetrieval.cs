using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UniDocs.Services;

internal static partial class DocumentRetrieval
{
    private const int QuestionLimit = 5;
    private const int SummaryLimit = 8;
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "are", "at", "about", "by", "can", "do", "does", "for", "from", "how", "i",
        "in", "is", "it", "me", "of", "on", "please", "show", "tell", "the", "this", "to",
        "what", "when", "where", "which", "who", "why", "with", "you",
        "biet", "cac", "cach", "cho", "cua", "dau", "day", "de",
        "duoc", "gi", "goi", "hay", "la", "lam", "mot", "nao", "nay", "nhu", "nhung",
        "o", "toi", "trong", "va", "vay", "voi"
    };

    public static IReadOnlyList<Passage> Select(IReadOnlyList<Passage> passages, string question)
    {
        if (string.IsNullOrWhiteSpace(question))
            return Spread(passages.DistinctBy(p => p.Text).ToList(), SummaryLimit);

        var foldedQuestion = Fold(question);
        var pageNumbers = PageReference().Matches(foldedQuestion)
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();
        var scoped = pageNumbers.Count == 0 ? passages :
            passages.Where(p => p.Page is int page && pageNumbers.Contains(page)).ToList();
        if (scoped.Count == 0) return [];

        var rankingQuestion = PageReference().Replace(foldedQuestion, " ");
        if (pageNumbers.Count != 0)
            rankingQuestion = PageInstruction().Replace(rankingQuestion.Trim(), " ");
        var queryTerms = Tokenize(rankingQuestion).Where(term => !StopWords.Contains(term))
            .Distinct(StringComparer.Ordinal).ToList();
        if (queryTerms.Count == 0)
            return pageNumbers.Count == 0 ? [] : Spread(scoped.ToList(), QuestionLimit);

        var candidates = scoped.Select(passage =>
        {
            var folded = Fold(passage.Text);
            var tokens = Tokenize(folded);
            return (Passage: passage, Folded: folded, Length: tokens.Count,
                Counts: tokens.GroupBy(token => token).ToDictionary(group => group.Key, group => group.Count()));
        }).ToList();
        var documentFrequency = queryTerms.ToDictionary(term => term,
            term => candidates.Count(candidate => candidate.Counts.ContainsKey(term)));
        double averageLength = Math.Max(1, candidates.Average(candidate => candidate.Length));
        var exactQuery = question.Normalize().ToLowerInvariant().Trim();
        var foldedPhrase = rankingQuestion.Trim();

        return candidates.Select(candidate =>
            {
                double score = 0;
                foreach (var term in queryTerms)
                {
                    if (!candidate.Counts.TryGetValue(term, out int frequency)) continue;
                    int matching = documentFrequency[term];
                    double weight = Math.Log(1 + (candidates.Count - matching + 0.5) / (matching + 0.5));
                    double lengthWeight = 0.25 + 0.75 * candidate.Length / averageLength;
                    score += weight * frequency * 2.2 / (frequency + 1.2 * lengthWeight);
                }
                if (score > 0 && foldedPhrase.Length > 0 && candidate.Folded.Contains(foldedPhrase, StringComparison.Ordinal))
                    score *= candidate.Passage.Text.Normalize().ToLowerInvariant().Contains(exactQuery, StringComparison.Ordinal) ? 2 : 1.5;
                return (candidate.Passage, candidate.Folded, Score: score);
            })
            .Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .DistinctBy(candidate => (candidate.Passage.Page, candidate.Folded))
            .Take(QuestionLimit).Select(candidate => candidate.Passage).ToList();
    }

    private static IReadOnlyList<Passage> Spread(IReadOnlyList<Passage> passages, int limit) =>
        passages.Count <= limit ? passages :
            Enumerable.Range(0, limit).Select(index => passages[index * (passages.Count - 1) / (limit - 1)]).ToList();

    private static List<string> Tokenize(string value) =>
        Words().Matches(value).Select(match => match.Value).ToList();

    private static string Fold(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character == 'đ' ? 'd' : character);
        }
        return builder.ToString();
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"(?<![\p{L}\p{Nd}])(?:trang|pages?)\s*[:#]?\s*([0-9]{1,6})(?![\p{L}\p{Nd}])", RegexOptions.CultureInvariant)]
    private static partial Regex PageReference();

    [GeneratedRegex(@"^(?:tom tat|giai thich|noi dung|summarize|summary of|explain)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PageInstruction();
}
