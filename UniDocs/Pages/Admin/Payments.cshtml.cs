using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Services;

namespace UniDocs.Pages.Admin
{
    [Authorize(Roles = "Admin")]
    public class PaymentsModel(AppDbContext context, VnPaySettlement settlement) : PageModel
    {
        public sealed record OrderItem(string Reference, string Email, long Amount, int Months, DateTime? CreatedAtUtc,
            DateTime? CompletedAtUtc, bool Succeeded, string? TransactionNo);

        public IList<OrderItem> Orders { get; set; } = new List<OrderItem>();
        public int CurrentPage { get; set; } = 1;
        public int TotalPages { get; set; }
        private const int PageSize = 20;

        public async Task OnGetAsync(int p = 1)
        {
            TotalPages = LibrarySearch.PageCount(await context.VnPayOrders.CountAsync(), PageSize);
            CurrentPage = LibrarySearch.BoundPage(p, TotalPages);
            Orders = await context.VnPayOrders
                .OrderByDescending(o => o.CreatedAtUtc ?? o.CompletedAtUtc).ThenBy(o => o.Reference)
                .Skip((CurrentPage - 1) * PageSize).Take(PageSize)
                .Select(o => new OrderItem(o.Reference,
                    context.Users.Where(u => u.Id == o.UserId).Select(u => u.Email).FirstOrDefault() ?? "",
                    o.AmountInMinorUnits / 100, o.VipMonths, o.CreatedAtUtc, o.CompletedAtUtc, o.Succeeded, o.GatewayTransactionNo))
                .ToListAsync();
        }

        // Ask VNPay about an order whose notification did not arrive
        public async Task<IActionResult> OnPostCheckAsync(string reference, int p = 1)
        {
            TempData["PaymentCheck"] = await settlement.ReconcileAsync(reference ?? "", HttpContext.RequestAborted);
            return RedirectToPage("./Payments", new { p });
        }
    }
}
