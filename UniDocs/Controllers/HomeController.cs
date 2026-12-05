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
            var (title, message, icon) = statusCode switch
            {
                400 => ("Request Not Accepted", "This form may have expired. Go back, reload the page and try again.", "bi-arrow-repeat text-warning"),
                403 => ("Access Denied", "Your account does not have permission to open this page.", "bi-shield-lock text-warning"),
                404 => ("Page Not Found!", "The requested page does not exist, or the document has been deleted.", "bi-search text-warning"),
                413 => ("File Too Large", "Please choose a file of 50 MiB or less.", "bi-file-earmark-x text-warning"),
                429 => ("Too Many Requests", "Please wait a minute and try again.", "bi-hourglass-split text-warning"),
                _ => ("Something Went Wrong", "The request could not be completed. Please try again later.", "bi-exclamation-triangle text-danger")
            };
            ViewBag.ErrorCode = statusCode ?? 500;
            ViewBag.ErrorTitle = title;
            ViewBag.ErrorMessage = message;
            ViewBag.ErrorIcon = icon;

            return View();
        }

    }
}
