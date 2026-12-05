using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models;
using UniDocs.Services;
using UniDocs.ViewModels;

namespace UniDocs.Pages.Admin
{
    [Authorize(Roles = "Admin")]
    public class CoursesModel : PageModel
    {
        private readonly AppDbContext _context;

        public CoursesModel(AppDbContext context)
        {
            _context = context;
        }

        // DocumentCount includes removed documents, because they still refer to the course.
        public IList<CourseCardItem> CourseList { get; set; } = new List<CourseCardItem>();

        [BindProperty]
        public Course CourseInput { get; set; } = new Course();

        public List<string> Departments { get; set; } = new List<string>();


        public int CurrentPage { get; set; } = 1;
        public int TotalPages { get; set; }
        public const int PageSize = 6;

        // Course page
        public async Task OnGetAsync(int p = 1)
        {
            TotalPages = LibrarySearch.PageCount(await _context.Courses.CountAsync(), PageSize);
            CurrentPage = LibrarySearch.BoundPage(p, TotalPages);

            CourseList = await _context.Courses
                .OrderByDescending(c => c.Id)
                .Skip((CurrentPage - 1) * PageSize)
                .Take(PageSize)
                .Select(c => new CourseCardItem(c.Id, c.CourseName, c.CourseCode, c.Department, c.Documents.Count()))
                .ToListAsync();

            Departments = await _context.Courses
                .Where(c => !string.IsNullOrEmpty(c.Department))
                .Select(c => c.Department!)
                .Distinct()
                .ToListAsync();
        }

        // Add course
        public async Task<IActionResult> OnPostAddCourseAsync()
        {
            ModelState.Remove("CourseInput.Id");
            ModelState.Remove("CourseInput.Documents");

            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Invalid course information!";
                return RedirectToPage("./Courses");
            }

            if (await _context.Courses.AnyAsync(c => c.CourseCode == CourseInput.CourseCode))
            {
                TempData["ErrorMessage"] = $"Course code \"{CourseInput.CourseCode}\" already exists!";
                return RedirectToPage("./Courses");
            }

            _context.Courses.Add(new Course
            {
                CourseName = CourseInput.CourseName,
                CourseCode = CourseInput.CourseCode,
                Department = CourseInput.Department
            });
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Course \"{CourseInput.CourseName}\" added successfully!";
            
            return RedirectToPage("./Courses");
        }

        // Edit course
        public async Task<IActionResult> OnPostEditCourseAsync(int id)
        {
            ModelState.Remove("CourseInput.Id");
            ModelState.Remove("CourseInput.Documents");

            var course = await _context.Courses.FindAsync(id);
            if (course == null)
                return NotFound();

            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Invalid course information!";
                return RedirectToPage("./Courses");
            }

            if (await _context.Courses.AnyAsync(c => c.CourseCode == CourseInput.CourseCode && c.Id != id))
            {
                TempData["ErrorMessage"] = $"Course code \"{CourseInput.CourseCode}\" already exists in another course!";
                return RedirectToPage("./Courses");
            }

            course.CourseName = CourseInput.CourseName;
            course.CourseCode = CourseInput.CourseCode;
            course.Department = CourseInput.Department;
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Course \"{course.CourseName}\" updated successfully!";
            
            return RedirectToPage("./Courses");
        }

        // Delete course
        public async Task<IActionResult> OnPostDeleteCourseAsync(int id)
        {
            var course = await _context.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
            if (course == null)
                return NotFound();

            // Check and delete in one statement, so a document uploaded in between is never removed with the course.
            if (await _context.Courses.Where(c => c.Id == id && !c.Documents.Any()).ExecuteDeleteAsync() == 0)
            {
                TempData["ErrorMessage"] = "Cannot delete a course that has documents!";
                return RedirectToPage("./Courses");
            }

            TempData["SuccessMessage"] = $"Course \"{course.CourseName}\" deleted!";
            return RedirectToPage("./Courses");
        }
    }
}
