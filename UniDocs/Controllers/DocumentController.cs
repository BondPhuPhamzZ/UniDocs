using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using UniDocs.Data;
using UniDocs.Services;
using Microsoft.AspNetCore.RateLimiting;
using UniDocs.Models;
using UniDocs.Models.Enums;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace UniDocs.Controllers
{
    [Authorize]
    public class DocumentController : Controller
    {
        private readonly AppDbContext _context;
        private readonly DocumentUploadFile _files;
        private readonly DocumentStudyService _study;
        private readonly DocumentSourceImages _sourceImages;

        public DocumentController(AppDbContext context, DocumentUploadFile files, DocumentStudyService study,
            DocumentSourceImages sourceImages)
        {
            _context = context;
            _files = files;
            _study = study;
            _sourceImages = sourceImages;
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
                .AnyAsync(u => u.IsActive);
            if (!accountExists) return Unauthorized();
            var existing = await _context.SavedDocuments
                .Where(s => s.UserId == userId && s.DocumentId == documentId).ToListAsync();
            bool shouldSave = saved ?? existing.Count == 0;
            if (shouldSave && existing.Count == 0)
            {
                if (!await _context.Documents.AnyAsync(d => d.Id == documentId &&
                    (d.Status == DocumentStatusEnum.Approved || d.Status == DocumentStatusEnum.Pending &&
                        (d.UserId == userId || User.IsInRole("Admin")))))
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

        [HttpGet]
        public IActionResult Download(int id) => RedirectToAction(nameof(Detail), new { id });

        [HttpPost]
        [ValidateAntiForgeryToken]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Download(int id, CancellationToken token)
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int userId))
                return Unauthorized();

            var document = await _context.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, token);
            if (document == null || !CanRead(document.Status, document.UserId))
                return NotFound(new { message = "Document unavailable." });

            var file = _files.Find(document.FilePath);
            if (file is null) return NotFound(new { message = "The file is no longer available." });

            FileStream stream;
            try
            {
                stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return NotFound(new { message = "The file is no longer available." });
            }

            bool handedOff = false;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(token);
                // Serialize quota changes across requests from the same account.
                var user = await _context.Users
                    .FromSqlInterpolated($"SELECT * FROM dbo.Users WITH (UPDLOCK) WHERE Id = {userId}")
                    .SingleOrDefaultAsync(token);
                if (user == null || !user.IsActive) return Forbid();

                var now = DateTime.Now;
                if (HasVipDownloads(user.VipExpirationDate, user.LastDownloadDate, user.DailyDownloadCount, now))
                {
                    user.DailyDownloadCount = user.LastDownloadDate?.Date == now.Date ? user.DailyDownloadCount + 1 : 1;
                    user.LastDownloadDate = now;
                }
                else if (user.Credits > 0) user.Credits--;
                else
                {
                    const string message = "You have no downloads left. Upload a document or upgrade your plan.";
                    if (Request.Headers.Accept.Any(value => value == "application/octet-stream"))
                        return Conflict(new { message });
                    TempData["ErrorMessage"] = message;
                    return RedirectToAction(nameof(Detail), new { id });
                }

                var target = _context.Documents.Where(d => d.Id == id && d.Status == document.Status);
                if (await target.ExecuteUpdateAsync(setters => setters
                    .SetProperty(d => d.DownloadCount, d => d.DownloadCount + 1), token) != 1)
                    return NotFound(new { message = "Document unavailable." });

                var count = await target.Select(d => d.DownloadCount).SingleAsync(token);
                await _context.SaveChangesAsync(token);
                await transaction.CommitAsync(token);

                Response.Headers.XContentTypeOptions = "nosniff";
                Response.Headers["X-Document-Download-Count"] = count.ToString(CultureInfo.InvariantCulture);
                Response.Headers["X-Document-Credits"] = user.Credits.ToString(CultureInfo.InvariantCulture);
                var result = File(stream, "application/octet-stream", document.Title + file.Extension);
                handedOff = true;
                return result;
            }
            finally
            {
                if (!handedOff) await stream.DisposeAsync();
            }
        }

        private static bool HasVipDownloads(DateTime? expiration, DateTime? lastDownload, int count, DateTime now) =>
            expiration > now && (lastDownload?.Date != now.Date || count < 10);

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
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int userId))
                return Unauthorized();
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

            if (!await _context.Courses.AnyAsync(c => c.Id == model.CourseId, HttpContext.RequestAborted))
            {
                ModelState.AddModelError(nameof(model.CourseId), "Please select an existing course.");
                ViewBag.Courses = await _context.Courses.ToListAsync();
                return View(model);
            }

            var (storedPath, file) = _files.Allocate(extension);
            try
            {
                await using var fileStream = file.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await uploadedFile.CopyToAsync(fileStream, HttpContext.RequestAborted);
            }
            catch
            {
                _files.Delete(storedPath);
                throw;
            }

            model.FilePath = storedPath;
            model.Description ??= string.Empty;
            model.AcademicYear ??= string.Empty;
            model.UploadDate = DateTime.Now;
            model.DownloadCount = 0;
            model.Status = Models.Enums.DocumentStatusEnum.Approved;

            model.UserId = userId;
            var token = HttpContext.RequestAborted;
            bool commitStarted = false;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(token);
                var affected = await _context.Users.Where(u => u.Id == userId && u.IsActive)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.Credits, u => u.Credits + 2), token);
                if (affected != 1)
                {
                    _files.Delete(storedPath);
                    return Forbid();
                }
                _context.Documents.Add(model);
                await _context.SaveChangesAsync(token);
                commitStarted = true;
                await transaction.CommitAsync(token);
            }
            catch
            {
                // Keep the file if the database commit outcome is unknown.
                if (!commitStarted) _files.Delete(storedPath);
                throw;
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

            if (!CanRead(document.Status, document.UserId))
            {
                return NotFound("This document does not exist or has been removed.");
            }

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(userIdStr))
            {
                var currentUser = await _context.Users.Where(u => u.Id == int.Parse(userIdStr))
                    .Select(u => new { u.Credits, IsSaved = u.SavedDocuments!.Any(s => s.DocumentId == id) }).SingleOrDefaultAsync();
                ViewBag.IsSaved = currentUser?.IsSaved ?? false;
                ViewBag.UserCredits = currentUser?.Credits ?? 0;
            }
            else
            {
                ViewBag.UserCredits = 0;
            }

            return View(document);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Report(ViewModels.ReportViewModel model, CancellationToken token)
        {
            bool json = Request.Headers.Accept.Any(value => value == "application/json");
            if (!ModelState.IsValid)
                return ReportError(400, "Please select a valid reason.");

            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int userId))
                return Unauthorized();

            await using var transaction = await _context.Database.BeginTransactionAsync(token);
            // Keep duplicate checks and the moderation threshold consistent across simultaneous reports.
            var document = await _context.Documents
                .FromSqlInterpolated($"SELECT * FROM dbo.Documents WITH (UPDLOCK) WHERE Id = {model.DocumentId}")
                .SingleOrDefaultAsync(token);
            if (document == null || !CanRead(document.Status, document.UserId))
                return NotFound(new { message = "Document unavailable." });

            var reports = _context.Reports.Where(r => r.DocumentId == model.DocumentId);
            if (await reports.AnyAsync(r => r.ReporterId == userId, token))
                return ReportError(409, "You have already reported this document.");

            _context.Reports.Add(new Report
            {
                DocumentId = model.DocumentId,
                ReporterId = userId,
                Reason = model.Reason.Trim(),
                ReportDate = DateTime.Now,
                Status = ReportStatusEnum.Pending
            });
            if (document.Status == DocumentStatusEnum.Approved &&
                await reports.CountAsync(r => r.Status == ReportStatusEnum.Pending, token) >= 2)
                document.Status = DocumentStatusEnum.Pending;

            await _context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            const string message = "Report submitted. An administrator will review it.";
            var stillVisible = CanRead(document.Status, document.UserId);
            if (stillVisible && json) return Json(new { message });
            TempData["SuccessMessage"] = message;
            if (json) return Json(new { message, redirectUrl = Url.Action("Detail", "Course", new { id = document.CourseId }) });
            return stillVisible ? RedirectToAction(nameof(Detail), new { id = model.DocumentId })
                : RedirectToAction("Detail", "Course", new { id = document.CourseId });

            IActionResult ReportError(int status, string message)
            {
                if (json) return StatusCode(status, new { message });
                TempData["ErrorMessage"] = message;
                return RedirectToAction(nameof(Detail), new { id = model.DocumentId });
            }
        }

        [AllowAnonymous]
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [SkipStatusCodePages]
        public async Task<IActionResult> Cover(int id, [FromServices] DocumentCoverService covers, CancellationToken token)
        {
            var doc = await _context.Documents.Where(d => d.Id == id)
                .Select(d => new { d.Status, d.UserId, d.FilePath }).SingleOrDefaultAsync(token);
            if (doc == null || !CanRead(doc.Status, doc.UserId) ||
                !doc.FilePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                return NotFound();

            var image = await covers.Get(id, doc.FilePath, token);
            if (image is null) return NotFound();
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(image, "image/jpeg");
        }

        [AllowAnonymous]
        [HttpGet]
        [EnableRateLimiting("study-source-image")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [SkipStatusCodePages]
        public async Task<IActionResult> StudySourceImage(int id, string? ticket, CancellationToken token)
        {
            var doc = await _context.Documents.Where(d => d.Id == id)
                .Select(d => new { d.Status, d.UserId, d.FilePath }).SingleOrDefaultAsync(token);
            if (doc == null || !CanRead(doc.Status, doc.UserId)) return NotFound();

            var image = await _sourceImages.Get(id, doc.FilePath, ticket, token);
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
            if (doc == null || !CanRead(doc.Status, doc.UserId))
                return NotFound(new { summary = "Document unavailable." });

            try
            {
                var answer = await _study.Answer(id, doc.FilePath, question, token);
                if (answer == null)
                    return StatusCode(429, new { summary = "The reader is busy. Please try again shortly." });
                if (answer.RetryAfterSeconds is int retryAfter)
                    Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                var response = new
                {
                    answer.Summary,
                    Sources = answer.Sources.Select(passage =>
                    {
                        var ticket = _sourceImages.CreateTicket(id, answer.SourceVersion, passage);
                        return new
                        {
                            passage.Source,
                            passage.Text,
                            passage.NeedsVerification,
                            PreviewUrl = ticket is null ? null : Url.Action(nameof(StudySourceImage), new { id, ticket })
                        };
                    }).ToList()
                };
                return answer.ErrorStatus is int status ? StatusCode(status, response) : Json(response);
            }
            catch (StudyInputException ex) { return UnprocessableEntity(new { summary = ex.Message }); }
            catch (PdfToolException ex)
            {
                HttpContext.RequestServices.GetRequiredService<ILogger<DocumentController>>()
                    .LogWarning("OCR unavailable for document {Id}: {Reason}", id, ex.Message);
                return StatusCode(503, new { summary = ex.Message });
            }
        }

        private bool CanRead(DocumentStatusEnum status, int ownerId) =>
            status == DocumentStatusEnum.Approved ||
            (status == DocumentStatusEnum.Pending && (User.IsInRole("Admin") ||
                ownerId.ToString() == User.FindFirstValue(ClaimTypes.NameIdentifier)));
    }
}
