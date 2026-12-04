using UniDocs.Models;

namespace UniDocs.ViewModels;

public sealed record CourseCardItem(int Id, string Name, string Code, string? Department, int DocumentCount);

public sealed record LibrarySearchViewModel(string Query, IReadOnlyList<Document> Documents,
    IReadOnlyList<CourseCardItem> Courses, int DocumentPage, int DocumentPages, int CoursePage, int CoursePages);
