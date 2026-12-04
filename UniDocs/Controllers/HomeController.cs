using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Services;

namespace UniDocs.Controllers
{
    public class HomeController : Controller
    {
        private readonly AppDbContext _context; 
        public HomeController(AppDbContext context)
        {
            _context = context;
        }

        // Home page
        public async Task<IActionResult> Index(string? query, CancellationToken token)
        {
            var term = LibrarySearch.Normalize(query);
            if (term.Length != 0) return RedirectToAction("Search", "Course", new { query = term });
            var documents = await _context.Documents.AsNoTracking().Include(d => d.Course)
                .Where(d => d.Status == Models.Enums.DocumentStatusEnum.Approved)
                .OrderByDescending(d => d.UploadDate).ThenByDescending(d => d.Id)
                .Take(8)
                .ToListAsync(token);

            return View(documents);
        }

        // Error

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error (int? statusCode = null)
        {
            ViewBag.ErrorCode = statusCode ?? 500;
            ViewBag.ErrorTitle = "System Error Occurred!";
            ViewBag.ErrorMessage = "We are fixing the issue. Please check back later!";
            ViewBag.ErrorIcon = "bi-exclamation-triangle text-danger";

            if (statusCode == 404)
            {
                ViewBag.ErrorCode = 404;
                ViewBag.ErrorTitle = "Page Not Found!";
                ViewBag.ErrorMessage = "The requested page does not exist, or the document has been deleted.";
                ViewBag.ErrorIcon = "bi-search text-warning";
            }

            return View();
        }

    }
}
