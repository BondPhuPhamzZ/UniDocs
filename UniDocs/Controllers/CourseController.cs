using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models.Enums;
using UniDocs.Services;
using UniDocs.ViewModels;

namespace UniDocs.Controllers;

public class CourseController(AppDbContext context) : Controller
{
    private const int PageSize = 6;

    public async Task<IActionResult> Index(string? query, int page = 1, CancellationToken token = default)
    {
        var term = LibrarySearch.Normalize(query);
        var courses = context.Courses.AsNoTracking();
        if (term.Length != 0) courses = LibrarySearch.MatchCourses(courses, term);

        int pages = LibrarySearch.PageCount(await courses.CountAsync(token), PageSize);
        page = LibrarySearch.BoundPage(page, pages);
        ViewBag.TotalPages = pages;
        ViewBag.CurrentPage = page;
        ViewBag.SearchQuery = term;

        var ordered = term.Length == 0 ? courses.OrderBy(c => c.CourseName).ThenBy(c => c.Id)
            : LibrarySearch.RankCourses(courses, term);
        return View(await LibrarySearch.ForCards(ordered.Skip((page - 1) * PageSize).Take(PageSize)).ToListAsync(token));
    }

    public async Task<IActionResult> Detail(int id, string? docQuery, int page = 1, CancellationToken token = default)
    {
        var course = await context.Courses.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, token);
        if (course == null) return NotFound("Course could not be found.");

        var term = LibrarySearch.Normalize(docQuery);
        var documents = context.Documents.AsNoTracking().Include(d => d.Course)
            .Where(d => d.CourseId == id && d.Status == DocumentStatusEnum.Approved);
        if (term.Length != 0) documents = LibrarySearch.MatchDocuments(documents, term, includeCourse: false);
        var total = await documents.CountAsync(token);
        var pages = LibrarySearch.PageCount(total, PageSize);
        page = LibrarySearch.BoundPage(page, pages);

        ViewBag.CourseName = course.CourseName;
        ViewBag.Department = course.Department;
        ViewBag.CourseId = id;
        ViewBag.DocQuery = term;
        ViewBag.TotalDocuments = total;
        ViewBag.TotalPages = pages;
        ViewBag.CurrentPage = page;

        var ordered = term.Length == 0 ? documents.OrderByDescending(d => d.UploadDate).ThenByDescending(d => d.Id)
            : LibrarySearch.RankDocuments(documents, term);
        return View(await ordered.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(token));
    }

    public IActionResult SearchSidebar(string? query) => RedirectToAction(nameof(Search), new { query });

    [HttpGet]
    public async Task<IActionResult> Search(string? query, int documentPage = 1, int coursePage = 1,
        CancellationToken token = default)
    {
        var term = LibrarySearch.Normalize(query);
        if (term.Length == 0) return RedirectToAction(nameof(Index));

        var documents = LibrarySearch.MatchDocuments(context.Documents.AsNoTracking()
            .Where(d => d.Status == DocumentStatusEnum.Approved), term);
        var courses = LibrarySearch.MatchCourses(context.Courses.AsNoTracking(), term);
        var documentPages = LibrarySearch.PageCount(await documents.CountAsync(token), PageSize);
        var coursePages = LibrarySearch.PageCount(await courses.CountAsync(token), PageSize);
        documentPage = LibrarySearch.BoundPage(documentPage, documentPages);
        coursePage = LibrarySearch.BoundPage(coursePage, coursePages);

        var matches = await LibrarySearch.RankDocuments(documents, term).Include(d => d.Course)
            .Skip((documentPage - 1) * PageSize).Take(PageSize).ToListAsync(token);
        var courseMatches = await LibrarySearch.ForCards(LibrarySearch.RankCourses(courses, term)
            .Skip((coursePage - 1) * PageSize).Take(PageSize)).ToListAsync(token);

        return View(new LibrarySearchViewModel(term, matches, courseMatches, documentPage, documentPages, coursePage, coursePages));
    }
}
