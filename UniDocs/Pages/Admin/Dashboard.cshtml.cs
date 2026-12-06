using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models;

namespace UniDocs.Pages.Admin
{
    [Authorize(Roles = "Admin")]
    public class DashboardModel : PageModel
    {
        private readonly AppDbContext _context;
        private readonly UniDocs.Services.DocumentUploadFile _files;
        private readonly ILogger<DashboardModel> _logger;

        public DashboardModel(AppDbContext context, UniDocs.Services.DocumentUploadFile files, ILogger<DashboardModel> logger)
        {
            _context = context;
            _files = files;
            _logger = logger;
        }

        public IList<Report> Reports { get; set; } = new List<Report>();

        public int CurrentPage { get; set; } = 1;
        public int TotalPages { get; set; }
        private const int PageSize = 20;

        public async Task OnGetAsync(int p = 1)
        {
            TotalPages = Services.LibrarySearch.PageCount(await _context.Reports.CountAsync(), PageSize);
            CurrentPage = Services.LibrarySearch.BoundPage(p, TotalPages);
            Reports = await _context.Reports.AsNoTracking()
                .Include(r => r.Document)
                .Include(r => r.Reporter)
                .OrderBy(r => r.Status).ThenByDescending(r => r.ReportDate).ThenByDescending(r => r.Id)
                .Skip((CurrentPage - 1) * PageSize).Take(PageSize)
                .ToListAsync();
        }

        // delete document
        public async Task<IActionResult> OnPostDeleteDocumentAsync(int id)
        {
            var document = await _context.Documents.FindAsync(id);
            if (document == null)
                return NotFound();

            document.Status = Models.Enums.DocumentStatusEnum.Deleted;
            document.RemovedByAdmin = true;
            
            var pendingReports = await _context.Reports.Where(r => r.DocumentId == id && r.Status == Models.Enums.ReportStatusEnum.Pending).ToListAsync();
            foreach(var report in pendingReports)
            {
                report.Status = Models.Enums.ReportStatusEnum.Finished; 
            }

            await _context.SaveChangesAsync();

            try { _files.Delete(document.FilePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not remove stored file for deleted document {DocumentId}", id);
            }
            TempData["SuccessMessage"] = "Document removed.";
            return RedirectToPage("./Dashboard");
        }

        // Dismiss
        public async Task<IActionResult> OnPostDismissReportAsync(int id)
        {
            var report = await _context.Reports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
            if (report == null)
                return NotFound();

            await using var transaction = await _context.Database.BeginTransactionAsync();
            var document = await _context.Documents
                .FromSqlInterpolated($"SELECT * FROM dbo.Documents WITH (UPDLOCK) WHERE Id = {report.DocumentId}")
                .SingleOrDefaultAsync();
            var pendingReports = await _context.Reports.Where(r => r.DocumentId == report.DocumentId && r.Status == Models.Enums.ReportStatusEnum.Pending).ToListAsync();
            foreach (var r in pendingReports)
            {
                r.Status = Models.Enums.ReportStatusEnum.Finished;
            }

            if (document?.Status == Models.Enums.DocumentStatusEnum.Pending)
            {
                document.Status = Models.Enums.DocumentStatusEnum.Approved;
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = "Report dismissed and document restored successfully!";
            return RedirectToPage("./Dashboard");
        }
    }
}
