using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models;
using UniDocs.Services;

namespace UniDocs.Controllers;

[Authorize]
public class PaymentController(AppDbContext context, IConfiguration configuration,
    ILogger<PaymentController> logger) : Controller
{
    [AllowAnonymous]
    [HttpGet]
    public IActionResult Pricing() => View();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePayment(int planId, CancellationToken token)
    {
        var (amount, months) = planId switch
        {
            1 => (49_000L, 1),
            2 => (119_000L, 3),
            3 => (399_000L, 12),
            _ => (0L, 0)
        };
        if (months == 0) return BadRequest("Gói cước không hợp lệ.");
        if (!TryUserId(out var userId)) return Challenge();

        var merchant = configuration["VnPay:TmnCode"];
        var signingSecret = configuration["VnPay:HashSecret"];
        var gateway = configuration["VnPay:BaseUrl"];
        var publicBase = configuration["VnPay:PublicBaseUrl"] ?? configuration["VS_TUNNEL_URL"];
        if (merchant is not { Length: 8 } || !merchant.All(char.IsAsciiLetterOrDigit)
            || string.IsNullOrWhiteSpace(signingSecret)
            || !TryHttpsUrl(gateway, out var gatewayUri)
            || !TryHttpsUrl(publicBase, out var publicUri))
            return StatusCode(503, "Payment is temporarily unavailable.");

        if (!await context.Users.AnyAsync(u => u.Id == userId && u.IsActive, token)) return Forbid();

        var order = new VnPayOrder
        {
            Reference = Guid.NewGuid().ToString("N"),
            UserId = userId,
            MerchantCode = merchant,
            AmountInMinorUnits = amount * 100,
            VipMonths = months
        };
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7));
        var payment = new VnPayLibrary();
        payment.AddRequestData("vnp_Version", configuration["VnPay:Version"] ?? "2.1.0");
        payment.AddRequestData("vnp_Command", "pay");
        payment.AddRequestData("vnp_TmnCode", order.MerchantCode);
        payment.AddRequestData("vnp_Amount", order.AmountInMinorUnits.ToString(CultureInfo.InvariantCulture));
        payment.AddRequestData("vnp_CreateDate", now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
        payment.AddRequestData("vnp_ExpireDate", now.AddMinutes(15).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
        payment.AddRequestData("vnp_CurrCode", "VND");
        payment.AddRequestData("vnp_IpAddr", HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1");
        payment.AddRequestData("vnp_Locale", "vn");
        payment.AddRequestData("vnp_OrderInfo", $"Mua goi VIP {months} thang");
        payment.AddRequestData("vnp_OrderType", "other");
        payment.AddRequestData("vnp_ReturnUrl", publicUri.AbsoluteUri.TrimEnd('/') + "/Payment/PaymentCallback");
        payment.AddRequestData("vnp_TxnRef", order.Reference);

        var redirect = payment.CreateRequestUrl(gatewayUri.AbsoluteUri, signingSecret);
        context.VnPayOrders.Add(order);
        await context.SaveChangesAsync(token);
        return Redirect(redirect);
    }

    [AllowAnonymous]
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Ipn(CancellationToken token)
    {
        if (!Request.Query.ContainsKey("vnp_SecureHash"))
            return IpnResult("97", "Missing signature");
        if (string.IsNullOrWhiteSpace(configuration["VnPay:HashSecret"]) ||
            string.IsNullOrWhiteSpace(configuration["VnPay:TmnCode"]))
            return IpnResult("99", "Payment is unavailable");
        if (!TryReadNotification(out var notification))
            return IpnResult("97", "Invalid signature or notification");

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            // Hold the order lock through the VIP update and commit, including retries from VNPay.
            var order = await context.VnPayOrders
                .FromSqlInterpolated($"SELECT * FROM dbo.VnPayOrders WITH (UPDLOCK) WHERE Reference = {notification.Reference}")
                .SingleOrDefaultAsync(token);
            if (order == null || order.MerchantCode != notification.MerchantCode)
                return IpnResult("01", "Order not found");
            if (order.AmountInMinorUnits != notification.Amount)
                return IpnResult("04", "Invalid amount");
            if (order.CompletedAtUtc.HasValue)
                return IpnResult("02", "Order already confirmed");

            if (notification.Succeeded)
            {
                if (await context.VnPayOrders.AnyAsync(o => o.MerchantCode == notification.MerchantCode
                    && o.GatewayTransactionNo == notification.TransactionNo, token))
                    return IpnResult("99", "Transaction already assigned");

                // Two different paid orders for one user must extend the same balance in sequence.
                var user = await context.Users
                    .FromSqlInterpolated($"SELECT * FROM dbo.Users WITH (UPDLOCK) WHERE Id = {order.UserId}")
                    .SingleAsync(token);
                var now = DateTime.Now;
                var start = user.VipExpirationDate is DateTime expiry && expiry > now ? expiry : now;
                user.VipExpirationDate = start.AddMonths(order.VipMonths);
                order.GatewayTransactionNo = notification.TransactionNo;
            }

            order.Succeeded = notification.Succeeded;
            order.CompletedAtUtc = DateTime.UtcNow;
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return IpnResult("00", "Confirm Success");
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            logger.LogError("Could not record a VNPay IPN for order {Reference} ({ErrorType})",
                notification.Reference, ex.GetType().Name);
            return IpnResult("99", "Could not record payment");
        }
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PaymentCallback(CancellationToken token)
    {
        if (!TryUserId(out var userId) || !TryReadNotification(out var notification))
            return RedirectToAction(nameof(Pricing));

        var order = await context.VnPayOrders.AsNoTracking()
            .SingleOrDefaultAsync(o => o.Reference == notification.Reference && o.UserId == userId, token);
        if (order == null || order.MerchantCode != notification.MerchantCode
            || order.AmountInMinorUnits != notification.Amount)
            return RedirectToAction(nameof(Pricing));

        if (!order.CompletedAtUtc.HasValue)
        {
            TempData["PaymentStatus"] = "Payment is awaiting confirmation from VNPay. Check your profile shortly.";
            return RedirectToAction(nameof(Pricing));
        }
        if (!order.Succeeded)
        {
            TempData["ErrorMessage"] = "VNPay reported an unsuccessful payment.";
            return RedirectToAction(nameof(Pricing));
        }

        TempData["SuccessMessage"] = "Chúc mừng bạn đã nâng cấp VIP thành công!";
        return RedirectToAction("Profile", "Account");
    }

    private bool TryReadNotification(out PaymentNotification notification)
    {
        notification = default;
        var secret = configuration["VnPay:HashSecret"];
        var merchant = configuration["VnPay:TmnCode"];
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(merchant))
            return false;

        var payment = new VnPayLibrary();
        foreach (var (key, values) in Request.Query)
        {
            if (!key.StartsWith("vnp_", StringComparison.Ordinal)) continue;
            if (values.Count != 1) return false;
            payment.AddResponseData(key, values.ToString());
        }
        if (!payment.ValidateSignature(payment.GetResponseData("vnp_SecureHash"), secret)
            || !string.Equals(payment.GetResponseData("vnp_TmnCode"), merchant, StringComparison.Ordinal))
            return false;

        var reference = payment.GetResponseData("vnp_TxnRef");
        var amountText = payment.GetResponseData("vnp_Amount");
        var response = payment.GetResponseData("vnp_ResponseCode");
        var status = payment.GetResponseData("vnp_TransactionStatus");
        var transactionNo = payment.GetResponseData("vnp_TransactionNo");
        bool succeeded = response == "00" && status == "00";
        if (!Guid.TryParseExact(reference, "N", out var referenceId)
            || !long.TryParse(amountText, NumberStyles.None, CultureInfo.InvariantCulture, out long amount) || amount <= 0
            || response.Length != 2 || !response.All(char.IsAsciiDigit)
            || status.Length != 2 || !status.All(char.IsAsciiDigit)
            || (succeeded && (transactionNo.Length is < 1 or > 15 || !transactionNo.All(char.IsAsciiDigit)
                              || transactionNo.All(c => c == '0'))))
            return false;

        notification = new PaymentNotification(referenceId.ToString("N"), merchant, amount, succeeded, transactionNo);
        return true;
    }

    private bool TryUserId(out int userId) =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static bool TryHttpsUrl(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps
            && !string.IsNullOrEmpty(parsed.Host) && string.IsNullOrEmpty(parsed.UserInfo)
            && string.IsNullOrEmpty(parsed.Query) && string.IsNullOrEmpty(parsed.Fragment))
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    private JsonResult IpnResult(string code, string message) =>
        new(new { RspCode = code, Message = message }, new System.Text.Json.JsonSerializerOptions());

    private readonly record struct PaymentNotification(
        string Reference, string MerchantCode, long Amount, bool Succeeded, string TransactionNo);
}
