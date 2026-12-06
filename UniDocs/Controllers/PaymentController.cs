using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models;
using UniDocs.Services;

namespace UniDocs.Controllers;

[Authorize]
public class PaymentController(AppDbContext context, IConfiguration configuration,
    VnPaySettlement settlement, ILogger<PaymentController> logger) : Controller
{
    [AllowAnonymous]
    [HttpGet]
    public IActionResult Pricing()
    {
        ViewData["PaymentAvailable"] = ReadCheckoutConfiguration() is not null;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(RequestLimits.Payment)]
    public async Task<IActionResult> CreatePayment(int planId, CancellationToken token)
    {
        var (amount, months) = planId switch
        {
            1 => (49_000L, 1),
            2 => (119_000L, 3),
            3 => (399_000L, 12),
            _ => (0L, 0)
        };
        if (months == 0) return PaymentError("Please choose one of the listed plans.");
        if (!TryUserId(out var userId)) return Challenge();

        if (ReadCheckoutConfiguration() is not { } checkout)
            return PaymentError("Payment is temporarily unavailable. Please try again later.");

        if (!await context.Users.AnyAsync(u => u.Id == userId && u.IsActive, token)) return Forbid();

        var order = new VnPayOrder
        {
            Reference = Guid.NewGuid().ToString("N"),
            UserId = userId,
            MerchantCode = checkout.Merchant,
            AmountInMinorUnits = amount * 100,
            VipMonths = months,
            CreatedAtUtc = DateTime.UtcNow
        };
        var payment = new VnPayLibrary();
        payment.AddRequestData("vnp_Version", configuration["VnPay:Version"] ?? "2.1.0");
        payment.AddRequestData("vnp_Command", "pay");
        payment.AddRequestData("vnp_TmnCode", order.MerchantCode);
        payment.AddRequestData("vnp_Amount", order.AmountInMinorUnits.ToString(CultureInfo.InvariantCulture));
        payment.AddRequestData("vnp_CreateDate", VnPaySettlement.FormatDate(order.CreatedAtUtc.Value));
        payment.AddRequestData("vnp_ExpireDate", VnPaySettlement.FormatDate(order.CreatedAtUtc.Value + VnPaySettlement.PaymentWindow));
        payment.AddRequestData("vnp_CurrCode", "VND");
        payment.AddRequestData("vnp_IpAddr", ClientAddress());
        payment.AddRequestData("vnp_Locale", "vn");
        payment.AddRequestData("vnp_OrderInfo", $"Mua goi VIP {months} thang");
        payment.AddRequestData("vnp_OrderType", "other");
        payment.AddRequestData("vnp_ReturnUrl", checkout.PublicBase.AbsoluteUri.TrimEnd('/') + "/Payment/PaymentCallback");
        payment.AddRequestData("vnp_TxnRef", order.Reference);

        var redirect = payment.CreateRequestUrl(checkout.Gateway.AbsoluteUri, checkout.SigningSecret);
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
            var (code, message) = await settlement.ApplyAsync(notification, token);
            return IpnResult(code, message);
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

        TempData["SuccessMessage"] = "Payment confirmed. Your VIP access is active.";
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

    private RedirectToActionResult PaymentError(string message)
    {
        TempData["ErrorMessage"] = message;
        return RedirectToAction(nameof(Pricing));
    }

    private string ClientAddress()
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        if (address is null) return "127.0.0.1";
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    private bool TryUserId(out int userId) =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private (string Merchant, string SigningSecret, Uri Gateway, Uri PublicBase)? ReadCheckoutConfiguration()
    {
        var merchant = configuration["VnPay:TmnCode"];
        var signingSecret = configuration["VnPay:HashSecret"];
        var gateway = configuration["VnPay:BaseUrl"];
        var publicBase = configuration["VnPay:PublicBaseUrl"] ?? configuration["VS_TUNNEL_URL"];
        if (merchant is not { Length: 8 } || !merchant.All(char.IsAsciiLetterOrDigit)
            || string.IsNullOrWhiteSpace(signingSecret)
            || !TryHttpsUrl(gateway, out var gatewayUri)
            || !TryHttpsUrl(publicBase, out var publicUri))
            return null;

        return (merchant, signingSecret, gatewayUri, publicUri);
    }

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
}
