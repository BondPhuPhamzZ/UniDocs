using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting; 
using Microsoft.AspNetCore.Authorization;
using UniDocs.Data;
using UniDocs.Services;
using Microsoft.AspNetCore.RateLimiting;
using UniDocs.Models;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace UniDocs.Controllers
{
    [Authorize]
    public class DocumentController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IWebHostEnvironment _env; 
        private readonly DocumentStudyService _study;

        public DocumentController(AppDbContext context, IWebHostEnvironment env, DocumentStudyService study)
        {
            _context = context;
            _env = env;
            _study = study;
        }

        // Save document
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveDocument(int documentId, bool? saved)
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier); 

            if (string.IsNullOrEmpty(userIdString))
                return RedirectToAction("Login", "Account");

            int userId = int.Parse(userIdString);

            using var transaction = await _context.Database.BeginTransactionAsync();
            // Serialize saves from the same account, including requests from different tabs.
            bool accountExists = await _context.Users
                .FromSqlInterpolated($"SELECT * FROM [Users] WITH (UPDLOCK) WHERE [Id] = {userId}")
                .AnyAsync();
            if (!accountExists) return Unauthorized();
            var existing = await _context.SavedDocuments
                .Where(s => s.UserId == userId && s.DocumentId == documentId).ToListAsync();
            bool shouldSave = saved ?? existing.Count == 0;
            if (shouldSave && existing.Count == 0)
            {
                if (!await _context.Documents.AnyAsync(d => d.Id == documentId &&
                    (d.Status == Models.Enums.DocumentStatusEnum.Approved || d.UserId == userId || User.IsInRole("Admin"))))
                    return NotFound();
                var newSave = new SavedDocument()
                {
                    UserId = userId,
                    DocumentId = documentId,
                    SavedDate = DateTime.Now
                };
                _context.SavedDocuments.Add(newSave);
            }
            if (!shouldSave) _context.SavedDocuments.RemoveRange(existing);
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            var message = shouldSave ? "Document saved to favorites." : "Removed from favorites.";
            if (Request.Headers.Accept.Any(value => value == "application/json"))
                return Json(new { saved = shouldSave, message });
            TempData["SuccessMessage"] = message;

            var referer = Request.Headers["Referer"].ToString();
            if (referer.Contains("Profile"))
                return RedirectToAction("Profile", "Account");
            return RedirectToAction("Detail", new { id = documentId });

        }

        // Download
        public async Task<IActionResult> Download(int id)
        {
            var document = await _context.Documents.FindAsync(id);
            if (document == null)
            {
                return NotFound("Document does not exists");
            }

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdStr)) 
                return RedirectToAction("Login", "Account");
            int userId = int.Parse(userIdStr);
            var user = await _context.Users.FindAsync(userId);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            bool isVip = user.VipExpirationDate.HasValue && user.VipExpirationDate.Value > DateTime.Now;

            if (isVip)
            {
                if (!user.LastDownloadDate.HasValue || user.LastDownloadDate.Value.Date != DateTime.Now.Date)
                {
                    user.DailyDownloadCount = 0; 
                }
            }

            // check 
            bool canDownload = false;
            if (isVip && user.DailyDownloadCount < 10)
            {
                user.DailyDownloadCount += 1;
                user.LastDownloadDate = DateTime.Now;
                canDownload = true;
            }
            else if (user.Credits > 0)
            {
                user.Credits -= 1;
                canDownload = true;
            }

            if (!canDownload)
            {
                return RedirectToAction("Detail", new { id = document.Id }); 
            }

            string physicalPath = Path.Combine(_env.WebRootPath, document.FilePath.TrimStart('/'));

            if (!System.IO.File.Exists(physicalPath))
            {
                return NotFound("Error: File not found on the server!");
            }

            document.DownloadCount += 1;
            await _context.SaveChangesAsync();

            byte[] fileBytes = await System.IO.File.ReadAllBytesAsync(physicalPath);
            string downloadName = document.Title + Path.GetExtension(physicalPath);

            return File(fileBytes, "application/octet-stream", downloadName);

        }

        // Upload page
        public async Task<IActionResult> Upload()
        {
            ViewBag.Courses = await _context.Courses.ToListAsync();
            return View();
        }
        // Upload
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(51 * 1024 * 1024)]
        public async Task<IActionResult> Upload([Bind("Title,Description,DocType,AcademicYear,CourseId")] Document model, IFormFile uploadedFile)
        {
            ModelState.Remove("FilePath");
            ModelState.Remove("User");
            ModelState.Remove("Course");
            ModelState.Remove("Description");
            ModelState.Remove("AcademicYear");

            if (!ModelState.IsValid)
            {
                ViewBag.Courses = await _context.Courses.ToListAsync();
                return View(model);
            }

            if (uploadedFile == null || uploadedFile.Length == 0)
            {
                ModelState.AddModelError(string.Empty, "Please select a file to upload!");
                ViewBag.Courses = await _context.Courses.ToListAsync();
                return View(model);
            }

            var allowedExtensions = new[] { ".pdf", ".doc", ".docx", ".ppt", ".pptx", ".xls", ".xlsx" };
            var extension = Path.GetExtension(uploadedFile.FileName).ToLowerInvariant();
            if (uploadedFile.Length > 50 * 1024 * 1024)
            {
                ModelState.AddModelError(nameof(uploadedFile), "Please select a file of 50 MiB or less.");
                ViewBag.Courses = await _context.Courses.ToListAsync();
                return View(model);
            }

            if (!allowedExtensions.Contains(extension))
            {
                ModelState.AddModelError(string.Empty, "Only PDF, Word, PowerPoint, Excel files are allowed!");
                ViewBag.Courses = await _context.Courses.ToListAsync();
                return View(model);
            }

            var fileName = $"{Guid.NewGuid():N}{extension}";
            var filePath = Path.Combine(_env.WebRootPath, "uploads", fileName);

            var directory = Path.GetDirectoryName(filePath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                await uploadedFile.CopyToAsync(fileStream);
            }

            model.FilePath = "/uploads/" + fileName;
            model.Description ??= string.Empty;
            model.AcademicYear ??= string.Empty;
            model.UploadDate = DateTime.Now;
            model.DownloadCount = 0;
            model.Status = Models.Enums.DocumentStatusEnum.Approved;

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            model.UserId = int.Parse(userIdStr);

            _context.Documents.Add(model);
            await _context.SaveChangesAsync();

            var currentUser = await _context.Users.FindAsync(model.UserId);
            if (currentUser != null)
            {
                currentUser.Credits += 2;
                await _context.SaveChangesAsync();
            }
            TempData["SuccessMessage"] = "Document uploaded successfully! You earned 2 Credits.";
            return RedirectToAction("Profile", "Account");

        }

        // Detail page
        [AllowAnonymous]
        public async Task<IActionResult> Detail(int id)
        {
            var document = await _context.Documents
                .Include(d => d.User)
                .Include(d => d.Course)
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == id);

            if (document == null)
            {
                return NotFound("This document could not be found!");
            }

            if (document.Status != Models.Enums.DocumentStatusEnum.Approved)
            {
                bool isAdmin = User.Identity != null && User.Identity.IsAuthenticated && User.IsInRole("Admin");
                bool isOwner = User.Identity != null && User.Identity.IsAuthenticated && document.UserId.ToString() == User.FindFirstValue(ClaimTypes.NameIdentifier);
                
                if (!isAdmin && !isOwner)
                {
                    return NotFound("This document does not exist or has been removed.");
                }
            }

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(userIdStr))
            {
                var currentUser = await _context.Users.Where(u => u.Id == int.Parse(userIdStr))
                    .Select(u => new { u.Credits, u.VipExpirationDate, u.LastDownloadDate, u.DailyDownloadCount,
                        IsSaved = u.SavedDocuments!.Any(s => s.DocumentId == id) }).SingleOrDefaultAsync();
                ViewBag.IsSaved = currentUser?.IsSaved ?? false;
                ViewBag.UserCredits = currentUser?.Credits ?? 0;
                
                bool isVip = currentUser?.VipExpirationDate > DateTime.Now;
                bool hasVipDownloadsLeft = currentUser != null && isVip && (currentUser.LastDownloadDate?.Date != DateTime.Now.Date || currentUser.DailyDownloadCount < 10);
                
                ViewBag.CanDownload = (ViewBag.UserCredits > 0) || hasVipDownloadsLeft;
            }
            else
            {
                ViewBag.UserCredits = 0; 
                ViewBag.CanDownload = false;
            }

            return View(document);
        }

        // Report
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Report(ViewModels.ReportViewModel model)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Reason is required!";
                return RedirectToAction("Detail", new { id = model.DocumentId });
            }

            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int userId))
                return RedirectToAction("Login", "Account");

            var existed = await _context.Reports
                .AnyAsync(r => r.DocumentId == model.DocumentId && r.ReporterId == userId);
            if (existed)
            {
                TempData["ErrorMessage"] = "You have already reported this document!";
                return RedirectToAction("Detail", new { id = model.DocumentId });
            }

            var report = new Report
            {
                DocumentId = model.DocumentId,
                ReporterId = userId,
                Reason = model.Reason,
                ReportDate = DateTime.Now,
                Status = Models.Enums.ReportStatusEnum.Pending
            };
            _context.Reports.Add(report);

            var reportCount = await _context.Reports.CountAsync(r => r.DocumentId == model.DocumentId && r.Status == Models.Enums.ReportStatusEnum.Pending) + 1;
            if (reportCount >= 3)
            {
                var docToHide = await _context.Documents.FindAsync(model.DocumentId);
                if (docToHide != null && docToHide.Status == Models.Enums.DocumentStatusEnum.Approved)
                {
                    docToHide.Status = Models.Enums.DocumentStatusEnum.Pending;
                }
            }

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = "Report submitted successfully! Admin will review it soon.";
            return RedirectToAction("Detail", new { id = model.DocumentId });
        }

        [AllowAnonymous]
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [SkipStatusCodePages]
        public async Task<IActionResult> Cover(int id, [FromServices] DocumentCoverService covers, CancellationToken token)
        {
            var path = await _context.Documents
                .Where(d => d.Id == id && d.Status == Models.Enums.DocumentStatusEnum.Approved)
                .Select(d => d.FilePath).SingleOrDefaultAsync(token);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                return NotFound();

            var image = await covers.Get(id, path, token);
            if (image is null) return NotFound();
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(image, "image/jpeg");
        }

        [AllowAnonymous]
        [HttpGet]
        [EnableRateLimiting("study")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public Task<IActionResult> AiSummary(int id, CancellationToken token) => Study(id, "", token);

        [AllowAnonymous]
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("study")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public Task<IActionResult> Ask(int id, [FromForm] string? question, CancellationToken token) =>
            Study(id, question?.Trim() ?? "", token);

        private async Task<IActionResult> Study(int id, string question, CancellationToken token)
        {
            if (question.Length > 300) return BadRequest(new { summary = "Questions can contain up to 300 characters." });
            var doc = await _context.Documents.Where(d => d.Id == id)
                .Select(d => new { d.Status, d.UserId, d.FilePath }).SingleOrDefaultAsync(token);
            if (doc == null || doc.Status == Models.Enums.DocumentStatusEnum.Deleted ||
                (doc.Status != Models.Enums.DocumentStatusEnum.Approved && !User.IsInRole("Admin")
                 && doc.UserId.ToString() != User.FindFirstValue(ClaimTypes.NameIdentifier)))
                return NotFound(new { summary = "Document unavailable." });

            try
            {
                var answer = await _study.Answer(id, doc.FilePath, question, token);
                return answer == null
                    ? StatusCode(429, new { summary = "The reader is busy. Please try again shortly." })
                    : Json(answer);
            }
            catch (StudyInputException ex) { return UnprocessableEntity(new { summary = ex.Message }); }
            catch (PdfToolException ex)
            {
                HttpContext.RequestServices.GetRequiredService<ILogger<DocumentController>>()
                    .LogWarning("OCR unavailable for document {Id}: {Reason}", id, ex.Message);
                return StatusCode(503, new { summary = ex.Message });
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
            {
                HttpContext.RequestServices.GetRequiredService<ILogger<DocumentController>>()
                    .LogWarning("Study provider unavailable for document {Id} ({ErrorType})", id, ex.GetType().Name);
                return StatusCode(503, new { summary = "The AI reader is temporarily unavailable." });
            }
        }
    }
}
