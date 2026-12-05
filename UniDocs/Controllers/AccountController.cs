using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using UniDocs.Data;
using UniDocs.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using UniDocs.Services;
using UniDocs.ViewModels;

namespace UniDocs.Controllers
{
    public class AccountController : Controller
    {
        private readonly AppDbContext _context;
        private readonly LoginThrottle _throttle;
        private readonly Services.SecurityService _securityService;
        private readonly Services.DocumentUploadFile _files;
        private readonly ILogger<AccountController> _logger;

        public AccountController(AppDbContext context, Services.SecurityService securityService,
            Services.DocumentUploadFile files, LoginThrottle throttle, ILogger<AccountController> logger)
        {
            _context = context;
            _securityService = securityService;
            _files = files;
            _throttle = throttle;
            _logger = logger;
        }

        // Login
        public IActionResult Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToLocal(returnUrl);
            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting(RequestLimits.SignIn)]
        public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
        {
            ViewData["ReturnUrl"] = returnUrl;
            if (!ModelState.IsValid)
            {
                model.Password = "";
                return View(model);
            }

            var address = RequestLimits.Address(HttpContext);
            if (_throttle.IsPaused(model.Email, address))
            {
                ModelState.AddModelError(string.Empty, "Too many failed attempts. Please wait 15 minutes and try again.");
                return View(model);
            }

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == model.Email);

            if (!_securityService.VerifyPassword(model.Password, user?.PasswordHash) || user == null)
            {
                _throttle.RecordFailure(model.Email, address);
                ModelState.AddModelError(string.Empty, "Invalid email or password!");
                return View(model);
            }

            if (user.IsActive == false)
            {
                ModelState.AddModelError(string.Empty, "Your account is locked. Please contact Admin!");
                return View(model);
            }

            _throttle.Clear(model.Email, address);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AccountSession.CreatePrincipal(user));

            if (Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
            return user.Role == Models.Enums.RoleEnum.Admin ? LocalRedirect("~/Admin/Dashboard") : RedirectToAction("Index", "Home");
        }

        private IActionResult RedirectToLocal(string? returnUrl) =>
            Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction("Index", "Home");

        // Register
        public ViewResult Register()
        {
            return View();
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting(RequestLimits.SignIn)]
        public async Task<IActionResult> Register(RegisterViewModel model)
        {
            if (!ModelState.IsValid)
            {
                model.Password = "";
                return View(model);
            }

            var emailTonTai = await _context.Users.AnyAsync(u => u.Email == model.Email);
            if (emailTonTai)
            {
                ModelState.AddModelError(string.Empty, "This email is already in use!");
                return View(model);
            }

            var newUser = new User
            {
                FirstName = model.FirstName,
                LastName = model.LastName,
                Email = model.Email,
                University = model.University,
                PasswordHash = _securityService.HashPassword(model.Password),

                Role = Models.Enums.RoleEnum.Student,
                IsActive = true
            };

            _context.Users.Add(newUser);
            try { await _context.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                // Another request registered the same email after the check above.
                ModelState.AddModelError(string.Empty, "This email is already in use!");
                return View(model);
            }

            TempData["SuccessMessage"] = "Registration successful! Please login.";
            return RedirectToAction("Login", "Account");

        }

        // Logout
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Index", "Home");
        }

        // Profile
        [Authorize]
        public async Task<IActionResult> Profile()
        {
            int userId = CurrentUserId;

            var user = await _context.Users
                .Include(u => u.Documents!)
                    .ThenInclude(d => d.Course)
                .Include(u => u.SavedDocuments!)
                    .ThenInclude(sd => sd.Document!)
                        .ThenInclude(d => d.Course)
                .FirstOrDefaultAsync(u => u.Id == userId);

            if (user == null)
            {
                return NotFound();
            }

            return View(user);
        }

        // Delete document
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteMyDocument(int id)
        {
            int userId = CurrentUserId;

            var document = await _context.Documents.FirstOrDefaultAsync(d => d.Id == id && d.UserId == userId);

            if (document == null)
            {
                return NotFound("The document does not exist or you do not have permission to delete it!");
            }

            document.Status = Models.Enums.DocumentStatusEnum.Deleted;

            var relatedReports = await _context.Reports.Where(r => r.DocumentId == id && r.Status == Models.Enums.ReportStatusEnum.Pending).ToListAsync();
            foreach (var report in relatedReports)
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
            return RedirectToAction("Profile");
        }

        // Update profile
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(UpdateProfileViewModel model)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Invalid information. Please check again.";
                return RedirectToAction("Profile");
            }

            int userId = CurrentUserId;

            var user = await _context.Users.FindAsync(userId);
            if (user == null) 
                return NotFound();

            user.FirstName = model.FirstName;
            user.LastName = model.LastName;
            user.University = model.University;

            await _context.SaveChangesAsync();
            await RefreshSession(user);

            TempData["SuccessMessage"] = "Profile updated successfully!";
            return RedirectToAction("Profile");
        }

        // Change pass
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Invalid password information. Please check again.";
                return RedirectToAction("Profile");
            }

            int userId = CurrentUserId;

            var user = await _context.Users.FindAsync(userId);
            if (user == null) return NotFound();

            if (!_securityService.VerifyPassword(model.CurrentPassword, user.PasswordHash))
            {
                TempData["ErrorMessage"] = "Current password is incorrect!";
                return RedirectToAction("Profile");
            }

            user.PasswordHash = _securityService.HashPassword(model.NewPassword);
            await _context.SaveChangesAsync();
            // Other devices are signed out. This one continues with a new session.
            await RefreshSession(user);

            TempData["SuccessMessage"] = "Password changed. Other devices have been signed out.";
            return RedirectToAction("Profile");
        }

        // Public profile
        [AllowAnonymous] 
        public async Task<IActionResult> PublicProfile(int id)
        {
            var user = await _context.Users
                .Include(u => u.Documents.Where(d => d.Status == Models.Enums.DocumentStatusEnum.Approved))
                    .ThenInclude(d => d.Course)
                .AsNoTracking() 
                .FirstOrDefaultAsync(u => u.Id == id);
            if (user == null)
            {
                return NotFound("User not found.");
            }
            return View(user);
        }

        private int CurrentUserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        private Task RefreshSession(User user) =>
            HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AccountSession.CreatePrincipal(user));
    }
}
