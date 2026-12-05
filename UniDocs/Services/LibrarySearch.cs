using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniDocs.Models;
using UniDocs.Models.Enums;
using UniDocs.ViewModels;

namespace UniDocs.Services;

internal static partial class LibrarySearch
{
    public const int QueryLimit = 120;

    public static string Normalize(string? value)
    {
        var query = value?.Trim() ?? "";
        return query.Length > QueryLimit ? query[..QueryLimit] : query;
    }

    /// <summary>
    /// Folds both fields to lower case without accents: "Đề thi" becomes "de thi". A single line break separates
    /// them, so one column answers both "is in either field" and "is in the first field".
    /// </summary>
    public static string SearchText(string first, string? second)
    {
        var text = Fold(first) + "\n" + Fold(second ?? "");
        return text.Length > 1000 ? text[..1000] : text;
    }

    public static IQueryable<Course> MatchCourses(IQueryable<Course> courses, string query)
    {
        var term = Fold(query);
        return courses.Where(c => c.SearchText.Contains(term));
    }

    public static IQueryable<Document> MatchDocuments(IQueryable<Document> documents, string query, bool includeCourse = true)
    {
        var term = Fold(query);
        return includeCourse
            ? documents.Where(d => d.SearchText.Contains(term) || d.Course!.SearchText.Contains(term))
            : documents.Where(d => d.SearchText.Contains(term));
    }

    public static IOrderedQueryable<Course> RankCourses(IQueryable<Course> courses, string query)
    {
        var term = Fold(query);
        var code = term + "\n";
        var namePrefix = "\n" + term;
        return courses.OrderByDescending(c => c.SearchText.StartsWith(code))
            .ThenByDescending(c => c.SearchText.Contains(namePrefix))
            .ThenBy(c => c.CourseName).ThenBy(c => c.Id);
    }

    public static IOrderedQueryable<Document> RankDocuments(IQueryable<Document> documents, string query)
    {
        var term = Fold(query);
        var title = term + "\n";
        var inTitle = "%" + LikeSpecial().Replace(term, @"\$0") + "%\n%";
        return documents.OrderByDescending(d => d.SearchText.StartsWith(title))
            .ThenByDescending(d => d.SearchText.StartsWith(term))
            .ThenByDescending(d => EF.Functions.Like(d.SearchText, inTitle, @"\"))
            .ThenByDescending(d => d.UploadDate).ThenByDescending(d => d.Id);
    }

    internal static string Fold(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character == 'đ' ? 'd' : character);
        }
        return Spaces().Replace(builder.ToString().Normalize(), " ").Trim();
    }

    [GeneratedRegex(@"[\\%_\[]")]
    private static partial Regex LikeSpecial();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static IQueryable<CourseCardItem> ForCards(IQueryable<Course> courses) =>
        courses.Select(c => new CourseCardItem(c.Id, c.CourseName, c.CourseCode, c.Department,
            c.Documents.Count(d => d.Status == DocumentStatusEnum.Approved)));

    public static int PageCount(int total, int pageSize) => (int)Math.Ceiling((double)total / pageSize);

    public static int BoundPage(int page, int totalPages) => Math.Clamp(page, 1, Math.Max(1, totalPages));
}
