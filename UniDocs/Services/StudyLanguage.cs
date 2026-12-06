using System.Text.RegularExpressions;

namespace UniDocs.Services;

internal static partial class StudyLanguage
{
    internal static string? Choose(string question, IReadOnlyList<Passage> passages)
    {
        if (IsVietnameseQuestion(question)) return "Vietnamese";
        if (EnglishWords().IsMatch(question.ToLowerInvariant())) return "English";

        var reliable = passages.Where(passage => !passage.NeedsVerification).ToList();
        var text = string.Join('\n', (reliable.Count == 0 ? passages : reliable)
            .DistinctBy(passage => passage.Text).Select(passage => passage.Text));
        var (vietnamese, english) = Signals(text);
        if (vietnamese > english) return "Vietnamese";
        return english > 0 ? "English" : null;
    }

    internal static bool IsVietnameseQuestion(string question) =>
        VietnameseMarks().IsMatch(question.Normalize().ToLowerInvariant()) ||
        VietnamesePhrases().IsMatch(question.ToLowerInvariant());

    internal static bool IsClearlyOffLanguage(string answer, string? language)
    {
        if (language is null) return false;
        var prose = Code().Replace(answer, " ");
        foreach (var part in Regex.Split(prose, @"\r?\n|(?<=[.!?])\s+"))
        {
            var (vi, en) = Signals(part);
            if (language == "Vietnamese" && en >= 3 && en >= 2 * Math.Max(vi, 1) ||
                language == "English" && vi >= 4 && vi >= 2 * Math.Max(en, 1))
                return true;
        }
        return false;
    }

    private static (int Vietnamese, int English) Signals(string text)
    {
        text = text.Normalize().ToLowerInvariant();
        int vietnamese = VietnameseMarkedWords().Matches(text).Count + VietnamesePhrases().Matches(text).Count;
        return (vietnamese, EnglishWords().Matches(text).Count);
    }

    [GeneratedRegex(@"[đăơưạ-ỹ]")]
    private static partial Regex VietnameseMarks();

    [GeneratedRegex(@"\p{L}*[đăơưạ-ỹ]\p{L}*")]
    private static partial Regex VietnameseMarkedWords();

    [GeneratedRegex(@"\b(?:tom tat|tom luoc|lam sao|hien thi|the nao|tai sao|giai thich|noi dung|viet bang|nhu the nao|cach nao|tai lieu|co the|nguoi dung)\b")]
    private static partial Regex VietnamesePhrases();

    [GeneratedRegex(@"\b(?:the|and|you|your|this|that|with|from|will|can|should|it|is|are|was|were|for|of|to|have|has|how|what|when|where|why|which|summari[sz]e|summary|shows)\b")]
    private static partial Regex EnglishWords();

    [GeneratedRegex(@"\x60{3}[\s\S]*?\x60{3}|\x60[^\r\n\x60]+\x60")]
    private static partial Regex Code();
}
