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

    public static IReadOnlyList<Passage> Select(IReadOnlyList<Passage> passages, string question, string? englishTerms = null)
    {
        var foldedQuestion = Fold(question);
        var pageNumbers = RequestedPages(question);
        var scoped = pageNumbers.Count == 0 ? passages :
            passages.Where(p => p.Page is int page && pageNumbers.Contains(page)).ToList();
        if (scoped.Count == 0) return [];

        if (IsOverview(question))
        {
            var distinct = scoped.GroupBy(passage => passage.Text)
                .Select(group => group.OrderBy(passage => passage.NeedsVerification).First()).ToList();
            if (pageNumbers.Count != 0) return SummarizePages(distinct);
            var samples = distinct.Where(p => !p.NeedsVerification).ToList();
            return Spread(samples.Count != 0 ? samples : distinct, SummaryLimit);
        }

        var rankingQuestion = PageReference().Replace(foldedQuestion, " ");
        if (pageNumbers.Count != 0)
            rankingQuestion = PageInstruction().Replace(rankingQuestion.Trim(), " ");
        var translated = englishTerms is null ? "" : PageReference().Replace(Fold(englishTerms), " ");
        var queryTerms = QueryTerms(string.IsNullOrWhiteSpace(translated) ? rankingQuestion : translated);
        if (queryTerms.Count == 0)
            return pageNumbers.Count == 0 ? [] : Spread(scoped.ToList(), QuestionLimit);

        var candidates = scoped.Select(passage =>
        {
            var folded = Fold(passage.Text);
            var tokens = Tokenize(folded);
            var counts = tokens.GroupBy(term => term).ToDictionary(group => group.Key, group => group.Count());
            // English search terms can match the words in an identifier such as WillAttend.
            if (englishTerms is not null)
            {
                foreach (Match identifier in Words().Matches(passage.Text))
                {
                    var parts = IdentifierBoundary().Split(identifier.Value);
                    if (parts.Length < 2) continue;
                    foreach (var part in parts) counts.TryAdd(Fold(part), 1);
                }
            }
            return (Passage: passage, Folded: folded, Length: tokens.Count,
                Counts: counts);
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
                return (candidate.Passage, candidate.Folded, Score: score * (candidate.Passage.NeedsVerification ? 0.72 : 1));
            })
            .Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .DistinctBy(candidate => (candidate.Passage.Page, candidate.Folded))
            .Take(QuestionLimit).Select(candidate => candidate.Passage).ToList();
    }

    internal static HashSet<int> RequestedPages(string question) =>
        PageReference().Matches(Fold(question)).Select(match =>
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();

    internal static bool IsSummary(string question) =>
        string.IsNullOrWhiteSpace(question) || SummaryInstruction().IsMatch(Fold(question).Trim());

    internal static bool IsOverview(string question)
    {
        if (string.IsNullOrWhiteSpace(question)) return true;
        var text = Fold(question).Trim();
        if (!SummaryInstruction().IsMatch(text)) return false;
        var topic = PageReference().Replace(SummaryInstruction().Replace(text, ""), " ");
        return OverviewFiller().IsMatch(string.Join(' ', Tokenize(topic)));
    }

    internal static bool HasStrongMatch(string question, IReadOnlyList<Passage> sources)
    {
        var folded = Fold(question);
        var rankingQuestion = PageReference().Replace(folded, " ");
        if (PageReference().IsMatch(folded)) rankingQuestion = PageInstruction().Replace(rankingQuestion.Trim(), " ");
        var terms = QueryTerms(rankingQuestion);
        if (terms.Count == 0) return sources.Count > 0;
        int required = Math.Min(3, Math.Max(1, (terms.Count + 2) / 3));
        return sources.Any(source => !source.NeedsVerification &&
            Tokenize(Fold(source.Text)).Intersect(terms, StringComparer.Ordinal).Take(required).Count() == required);
    }

    private static List<string> QueryTerms(string value) => Tokenize(value).Where(term => !StopWords.Contains(term))
        .Distinct(StringComparer.Ordinal).ToList();

    private static IReadOnlyList<Passage> SummarizePages(IReadOnlyList<Passage> passages)
    {
        if (passages.Count <= SummaryLimit) return passages;
        var priority = passages.Select((passage, index) => (Passage: passage, Index: index))
            .GroupBy(item => (item.Passage.Page, item.Passage.SlidePosition))
            .SelectMany(group => group.OrderByDescending(item =>
                Math.Min(600, item.Passage.Text.Count(char.IsLetterOrDigit)) *
                (item.Passage.NeedsVerification ? 0.85 : 1))
                .Select((item, rank) => (item.Passage, item.Index, Rank: rank)))
            .GroupBy(item => item.Rank).OrderBy(group => group.Key);

        var chosen = new List<(Passage Passage, int Index, int Rank)>();
        foreach (var group in priority)
        {
            chosen.AddRange(Spread(group.OrderBy(item => item.Index).ToList(), SummaryLimit - chosen.Count));
            if (chosen.Count == SummaryLimit) break;
        }
        return chosen.OrderBy(item => item.Index).Select(item => item.Passage).ToList();
    }

    private static IReadOnlyList<T> Spread<T>(IReadOnlyList<T> items, int limit)
    {
        if (items.Count <= limit) return items;
        if (limit == 1) return [items[items.Count / 2]];
        return Enumerable.Range(0, limit).Select(index => items[index * (items.Count - 1) / (limit - 1)]).ToList();
    }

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

    [GeneratedRegex(@"^(?:(?:hay|vui long|xin|(?:ban )?co the|please|could you|can you|would you)\s+)?(?:tom tat|tom luoc|summari[sz]e|(?:give me (?:a |the )?)?summary)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SummaryInstruction();

    [GeneratedRegex(@"^(?:(?:noi dung|tai lieu|bai giang|van ban|cua|nay|cho toi|giup minh|giup toi|va|cac|the|this|that|my|document|pdf|of|and|in|on|from|content|please)\b\s*)*(?:(?:duoc )?khong|nhe)?$", RegexOptions.CultureInvariant)]
    private static partial Regex OverviewFiller();

    [GeneratedRegex(@"(?<=[\p{Ll}\p{Nd}])(?=\p{Lu})", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierBoundary();
}
