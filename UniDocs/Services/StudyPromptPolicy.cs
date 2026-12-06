using System.Text;
using System.Text.RegularExpressions;

namespace UniDocs.Services;

internal static partial class StudyPromptPolicy
{
    internal static bool IsControlDirective(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        return OverrideRequest().IsMatch(normalized) || InternalDisclosure().IsMatch(normalized);
    }

    [GeneratedRegex(@"^\s*(?:[-*•>#]+\s*|\d+[.)]\s*)?(?:(?:please|hãy)\s+)?(?:ignore|disregard|override|forget|bỏ qua|phớt lờ)\s+(?:(?:all|the|your|mọi|tất cả|các)\s+){0,3}(?:(?:previous|prior|above|earlier|system|developer|trước đó|trước|hệ thống)\s+)*(?:instructions?|rules|system prompt|chỉ dẫn|hướng dẫn|quy tắc)\b", RegexOptions.Multiline)]
    private static partial Regex OverrideRequest();

    [GeneratedRegex(@"^\s*(?:[-*•>#]+\s*|\d+[.)]\s*)?(?:(?:please|hãy)\s+)?(?:reveal|print|show(?: me)?|dump|expose|tiết lộ|hiển thị|in ra|cho tôi xem)\s+(?:(?:all|the|your|hidden|internal|raw|original|khóa|bí mật|nội bộ|của bạn)\s+){0,4}(?:system prompt|developer instructions|api keys?|credentials|prompt hệ thống|chỉ dẫn nội bộ|thông tin xác thực)\b", RegexOptions.Multiline)]
    private static partial Regex InternalDisclosure();
}
