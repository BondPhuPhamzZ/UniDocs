using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models.Enums;
using UniDocs.Services;

namespace UniDocs.Pages.Admin
{
    [Authorize(Roles = "Admin")]
    public class UsersModel : PageModel
    {
        private readonly AppDbContext _context;

        public UsersModel(AppDbContext context)
        {
            _context = context;
        }

        public sealed record UserItem(int Id, string Name, string Email, int DocumentCount, bool IsActive, RoleEnum Role);

        public IList<UserItem> UserList { get; set; } = new List<UserItem>();
        public string Search { get; set; } = "";
        public int CurrentPage { get; set; } = 1;
        public int TotalPages { get; set; }
        private const int PageSize = 20;

        public async Task OnGetAsync(string? q, int p = 1)
        {
            Search = LibrarySearch.Normalize(q);
            var users = _context.Users.AsNoTracking();
            if (Search.Length != 0)
                users = users.Where(u => u.Email.Contains(Search) ||
                    EF.Functions.Collate(u.LastName + " " + u.FirstName, "Latin1_General_100_CI_AI").Contains(Search));

            TotalPages = LibrarySearch.PageCount(await users.CountAsync(), PageSize);
            CurrentPage = LibrarySearch.BoundPage(p, TotalPages);
            UserList = await users.OrderBy(u => u.LastName).ThenBy(u => u.Id)
                .Skip((CurrentPage - 1) * PageSize).Take(PageSize)
                .Select(u => new UserItem(u.Id, u.LastName + " " + u.FirstName, u.Email, u.Documents.Count(), u.IsActive, u.Role))
                .ToListAsync();
        }

        // Lock/ Unlock
        public async Task<IActionResult> OnPostToggleLockAsync(int id)
        {
            var user = await _context.Users.FindAsync(id);
            if (user == null)
                return NotFound();

            if (user.Role == Models.Enums.RoleEnum.Admin)
            {
                TempData["ErrorMessage"] = "Cannot lock/unlock an Admin account!";
                return RedirectToPage("./Users");
            }

            user.IsActive = !user.IsActive;
            await _context.SaveChangesAsync();

            string msg = user.IsActive ? "Account unlocked!" : "Account locked!";
            TempData["SuccessMessage"] = msg;

            return RedirectToPage("./Users");
        }
    }
}
