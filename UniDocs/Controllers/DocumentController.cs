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
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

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
                    SavedDate = VietnamTime.Now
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

                if (!DownloadQuota.TryUse(user, VietnamTime.Now))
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

        // Upload page
        public Task<IActionResult> Upload() => UploadForm(new Document());

        // Upload
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting(RequestLimits.Upload)]
        [RequestSizeLimit(51 * 1024 * 1024)]
        public async Task<IActionResult> Upload([Bind("Title,Description,DocType,AcademicYear,CourseId")] Document model, IFormFile? uploadedFile)
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int userId))
                return Unauthorized();
            var token = HttpContext.RequestAborted;
            ModelState.Remove("FilePath");
            ModelState.Remove("Description");
            ModelState.Remove("AcademicYear");
            if (!ModelState.IsValid) return await UploadForm(model);

            if (uploadedFile == null || uploadedFile.Length == 0)
                return await UploadForm(model, "Please select a file to upload!");
            if (uploadedFile.Length > 50 * 1024 * 1024)
                return await UploadForm(model, "Please select a file of 50 MiB or less.");
            var extension = Path.GetExtension(uploadedFile.FileName).ToLowerInvariant();
            if (!UploadedFileCheck.Extensions.Contains(extension))
                return await UploadForm(model, "Only PDF, Word, PowerPoint, Excel files are allowed!");
            if (!ViewModels.DocumentTypes.Labels.ContainsKey(model.DocType ?? ""))
                return await UploadForm(model, "Please select a document type from the list.");
            if (!await _context.Courses.AnyAsync(c => c.Id == model.CourseId, token))
                return await UploadForm(model, "Please select an existing course.");

            // The file stays unlisted in private storage until every check and the database commit succeed.
            var (storedPath, file) = _files.Allocate(extension);
            bool keepFile = false;
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var source = uploadedFile.OpenReadStream())
                await using (var target = file.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await source.ReadAsync(buffer, token)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await target.WriteAsync(buffer.AsMemory(0, read), token);
                    }
                }
                if (await Task.Run(() => UploadedFileCheck.FindProblem(file, extension), token) is { } problem)
                    return await UploadForm(model, problem);

                model.ContentHash = Convert.ToHexString(hash.GetHashAndReset());
                model.FilePath = storedPath;
                model.Description ??= string.Empty;
                model.AcademicYear ??= string.Empty;
                model.UploadDate = VietnamTime.Now;
                model.DownloadCount = 0;
                model.Status = DocumentStatusEnum.Approved;
                model.UserId = userId;

                await using var transaction = await _context.Database.BeginTransactionAsync(token);
                // Serialize uploads from one account, so the daily limits hold across simultaneous requests.
                var user = await _context.Users
                    .FromSqlInterpolated($"SELECT * FROM dbo.Users WITH (UPDLOCK) WHERE Id = {userId}")
                    .SingleOrDefaultAsync(token);
                if (user == null || !user.IsActive) return Forbid();

                var today = model.UploadDate.Date;
                int uploadedToday = await _context.Documents.CountAsync(d => d.UserId == userId && d.UploadDate >= today, token);
                if (uploadedToday >= UploadsPerDay)
                    return await UploadForm(model, $"You can upload up to {UploadsPerDay} documents a day. Please continue tomorrow.");

                var copies = await _context.Documents.Where(d => d.ContentHash == model.ContentHash)
                    .Select(d => new { d.Status, d.RemovedByAdmin }).ToListAsync(token);
                if (copies.Any(d => d.RemovedByAdmin))
                    return await UploadForm(model, "An administrator removed this file earlier, so it cannot be shared again.");
                if (copies.Any(d => d.Status != DocumentStatusEnum.Deleted))
                    return await UploadForm(model, DuplicateFile);

                // Uploading, deleting and uploading the same file again earns nothing.
                bool rewarded = copies.Count == 0 && uploadedToday < RewardedUploadsPerDay;
                if (rewarded) user.Credits += 2;
                _context.Documents.Add(model);
                try { await _context.SaveChangesAsync(token); }
                catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
                {
                    return await UploadForm(model, DuplicateFile); // Another account shared it at the same moment.
                }

                keepFile = true; // Keep the file if the outcome of the commit is unknown.
                await transaction.CommitAsync(token);
                TempData["SuccessMessage"] = rewarded
                    ? "Document uploaded successfully! You earned 2 Credits."
                    : copies.Count != 0
                        ? "Document uploaded. This file was shared before, so it earned no Credits."
                        : $"Document uploaded. Credits are earned for the first {RewardedUploadsPerDay} uploads each day.";
                return RedirectToAction("Profile", "Account");
            }
            finally
            {
                if (!keepFile) _files.Delete(storedPath);
            }
        }

        private const int UploadsPerDay = 20;
        private const int RewardedUploadsPerDay = 5;
        private const string DuplicateFile = "This file is already in the library. Search for it instead of uploading a copy.";

        private async Task<IActionResult> UploadForm(Document model, string? error = null)
        {
            if (error != null) ModelState.AddModelError(string.Empty, error);
            ViewBag.Courses = await _context.Courses.AsNoTracking().OrderBy(c => c.CourseName).ToListAsync();
            return View(nameof(Upload), model);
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
                ReportDate = VietnamTime.Now,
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
        [EnableRateLimiting(RequestLimits.StudySourceImage)]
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
        [EnableRateLimiting(RequestLimits.Study)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public Task<IActionResult> AiSummary(int id, CancellationToken token) => Study(id, "", token);

        [AllowAnonymous]
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting(RequestLimits.Study)]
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
