using Microsoft.EntityFrameworkCore;
using UniDocs.Models;
using UniDocs.Models.Enums;
using UniDocs.ViewModels;

namespace UniDocs.Services;

internal static class LibrarySearch
{
    public const int QueryLimit = 120;
    private const string Collation = "Latin1_General_100_CI_AI";

    public static string Normalize(string? value)
    {
        var query = value?.Trim() ?? "";
        return query.Length > QueryLimit ? query[..QueryLimit] : query;
    }

    public static IQueryable<Course> MatchCourses(IQueryable<Course> courses, string query) =>
        courses.Where(c => EF.Functions.Collate(c.CourseName, Collation).Contains(query) ||
            EF.Functions.Collate(c.CourseCode, Collation).Contains(query));

    public static IQueryable<Document> MatchDocuments(IQueryable<Document> documents, string query, bool includeCourse = true)
    {
        if (!includeCourse)
            return documents.Where(d => EF.Functions.Collate(d.Title, Collation).Contains(query) ||
                EF.Functions.Collate(d.Description, Collation).Contains(query));

        return documents.Where(d => EF.Functions.Collate(d.Title, Collation).Contains(query) ||
            EF.Functions.Collate(d.Description, Collation).Contains(query) ||
            d.Course != null && (EF.Functions.Collate(d.Course.CourseCode, Collation).Contains(query) ||
                EF.Functions.Collate(d.Course.CourseName, Collation).Contains(query)));
    }

    public static IOrderedQueryable<Course> RankCourses(IQueryable<Course> courses, string query) =>
        courses.OrderByDescending(c => EF.Functions.Collate(c.CourseCode, Collation) == query)
            .ThenByDescending(c => EF.Functions.Collate(c.CourseName, Collation).StartsWith(query))
            .ThenBy(c => c.CourseName).ThenBy(c => c.Id);

    public static IOrderedQueryable<Document> RankDocuments(IQueryable<Document> documents, string query) =>
        documents.OrderByDescending(d => EF.Functions.Collate(d.Title, Collation) == query)
            .ThenByDescending(d => EF.Functions.Collate(d.Title, Collation).StartsWith(query))
            .ThenByDescending(d => EF.Functions.Collate(d.Title, Collation).Contains(query))
            .ThenByDescending(d => d.UploadDate).ThenByDescending(d => d.Id);

    public static IQueryable<CourseCardItem> ForCards(IQueryable<Course> courses) =>
        courses.Select(c => new CourseCardItem(c.Id, c.CourseName, c.CourseCode, c.Department,
            c.Documents.Count(d => d.Status == DocumentStatusEnum.Approved)));

    public static int PageCount(int total, int pageSize) => (int)Math.Ceiling((double)total / pageSize);

    public static int BoundPage(int page, int totalPages) => Math.Clamp(page, 1, Math.Max(1, totalPages));
}
