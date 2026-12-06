using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models;

namespace UniDocs.Services;

public readonly record struct PaymentNotification(
    string Reference, string MerchantCode, long Amount, bool Succeeded, string TransactionNo);

/// <summary>Records verified payment results. The IPN and the manual check with VNPay both end here.</summary>
public sealed class VnPaySettlement(AppDbContext db, IConfiguration configuration, IHttpClientFactory clients,
    ILogger<VnPaySettlement> logger)
{
    public const string HttpClientName = "VnPay";
    private const string DefaultApiUrl = "https://sandbox.vnpayment.vn/merchant_webapi/api/transaction";

    // The payment page closes after 15 minutes. A pending order is worth checking after that.
    public static readonly TimeSpan PaymentWindow = TimeSpan.FromMinutes(15);

    public static string FormatDate(DateTime utc) =>
        VietnamTime.FromUtc(utc).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

    /// <summary>Returns the response code and message defined by the VNPay IPN contract.</summary>
    public async Task<(string Code, string Message)> ApplyAsync(PaymentNotification notification, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        // Hold the order lock through the VIP update and commit, including retries from VNPay.
        var order = await db.VnPayOrders
            .FromSqlInterpolated($"SELECT * FROM dbo.VnPayOrders WITH (UPDLOCK) WHERE Reference = {notification.Reference}")
            .SingleOrDefaultAsync(token);
        if (order == null || order.MerchantCode != notification.MerchantCode) return ("01", "Order not found");
        if (order.AmountInMinorUnits != notification.Amount) return ("04", "Invalid amount");
        if (order.CompletedAtUtc.HasValue) return ("02", "Order already confirmed");

        if (notification.Succeeded)
        {
            if (await db.VnPayOrders.AnyAsync(o => o.MerchantCode == notification.MerchantCode
                && o.GatewayTransactionNo == notification.TransactionNo, token))
                return ("99", "Transaction already assigned");

            // Two different paid orders for one user must extend the same balance in sequence.
            var user = await db.Users
                .FromSqlInterpolated($"SELECT * FROM dbo.Users WITH (UPDLOCK) WHERE Id = {order.UserId}")
                .SingleAsync(token);
            var now = VietnamTime.Now;
            var start = user.VipExpirationDate is DateTime expiry && expiry > now ? expiry : now;
            user.VipExpirationDate = start.AddMonths(order.VipMonths);
            order.GatewayTransactionNo = notification.TransactionNo;
        }

        order.Succeeded = notification.Succeeded;
        order.CompletedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return ("00", "Confirm Success");
    }

    /// <summary>Asks VNPay for the result of a pending order whose IPN never arrived.</summary>
    public async Task<string> ReconcileAsync(string reference, CancellationToken token)
    {
        var order = await db.VnPayOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Reference == reference, token);
        if (order == null) return "Order not found.";
        if (order.CompletedAtUtc.HasValue) return "This order already has a final result.";
        if (order.CreatedAtUtc is not DateTime created)
            return "This order was created before check support. Look it up in the VNPay merchant portal.";
        if (DateTime.UtcNow - created < PaymentWindow) return "The customer can still pay this order. Check it again later.";

        var secret = configuration["VnPay:HashSecret"];
        if (string.IsNullOrWhiteSpace(secret) || configuration["VnPay:TmnCode"] != order.MerchantCode)
            return "VNPay is not configured for the merchant of this order.";

        JsonElement reply;
        try
        {
            using var client = clients.CreateClient(HttpClientName);
            using var response = await client.PostAsJsonAsync(configuration["VnPay:ApiUrl"] ?? DefaultApiUrl,
                CreateQuery(order, created, secret), (JsonSerializerOptions?)null, token);
            response.EnsureSuccessStatusCode();
            reply = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is HttpRequestException or JsonException or NotSupportedException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            logger.LogWarning("VNPay query failed for order {Reference} ({ErrorType})", reference, ex.GetType().Name);
            return "VNPay could not be reached. Try again later.";
        }

        if (reply.ValueKind != JsonValueKind.Object) return "VNPay returned an unreadable result.";
        var code = Field(reply, "vnp_ResponseCode");
        if (!HasValidSignature(reply, secret))
        {
            var errorCode = code.Length == 2 && code.All(char.IsAsciiDigit) ? code : "unknown";
            var errorMessage = CleanDiagnosticText(Field(reply, "vnp_Message"), secret, 200);
            var fields = string.Join(", ", reply.EnumerateObject().Select(field => field.Name));
            logger.LogWarning(
                "VNPay query for order {ReferencePrefix} returned an unverified response. Code: {Code}. Provider message: {ProviderMessage}. Response fields: {ResponseFields}. Has SecureHash: {HasSecureHash}.",
                reference[..Math.Min(reference.Length, 6)], errorCode, errorMessage,
                CleanDiagnosticText(fields, secret, 1200), reply.TryGetProperty("vnp_SecureHash", out _));
            if (code != "00")
            {
                var detail = string.IsNullOrWhiteSpace(errorMessage) ? "No message provided" : errorMessage;
                return $"VNPay could not answer this check (code {errorCode}: {detail}). The order was not changed.";
            }

            return "VNPay returned a result that could not be verified. The order was not changed.";
        }
        // Keep the order open, because a wrong lookup must not block a late IPN for a real payment.
        if (code == "91") return "VNPay has no payment for this order.";
        if (code != "00")
        {
            logger.LogWarning("VNPay query for order {Reference} was refused with code {Code}", reference, code);
            return $"VNPay could not answer this check (code {code}). The order was not changed.";
        }
        if (Field(reply, "vnp_TxnRef") != reference || Field(reply, "vnp_TmnCode") != order.MerchantCode)
            return "VNPay returned a different order. Nothing was changed.";

        var status = Field(reply, "vnp_TransactionStatus");
        bool paid = status == "00" && Field(reply, "vnp_TransactionType") == "01";
        // 01 is still open at VNPay. Other unusual states (reversal, refund, suspected fraud) need a person.
        if (!paid && status != "02")
            return status == "01" ? "VNPay has not finished this payment yet."
                : $"VNPay reports status {status}. Review this order in the VNPay merchant portal.";

        long amount = order.AmountInMinorUnits;
        var transactionNo = Field(reply, "vnp_TransactionNo");
        if (paid && (!long.TryParse(Field(reply, "vnp_Amount"), NumberStyles.None, CultureInfo.InvariantCulture, out amount)
            || transactionNo.Length is < 1 or > 15 || !transactionNo.All(char.IsAsciiDigit)))
            return "VNPay returned an incomplete result. The order was not changed.";

        var (result, message) = await ApplyAsync(
            new PaymentNotification(reference, order.MerchantCode, amount, paid, transactionNo), token);
        return result switch
        {
            "00" => paid ? "VNPay confirmed the payment. VIP access was extended." : "VNPay has no successful payment. The order was closed.",
            "02" => "This order already has a final result.",
            _ => $"The order was not changed: {message}."
        };
    }

    private static Dictionary<string, string> CreateQuery(VnPayOrder order, DateTime created, string secret)
    {
        var query = new Dictionary<string, string>
        {
            ["vnp_RequestId"] = Guid.NewGuid().ToString("N"),
            ["vnp_Version"] = "2.1.0",
            ["vnp_Command"] = "querydr",
            ["vnp_TmnCode"] = order.MerchantCode,
            ["vnp_TxnRef"] = order.Reference,
            ["vnp_TransactionDate"] = FormatDate(created),
            ["vnp_CreateDate"] = FormatDate(DateTime.UtcNow),
            ["vnp_IpAddr"] = "127.0.0.1",
            ["vnp_OrderInfo"] = "Kiem tra don " + order.Reference
        };
        // The signature covers the fields in exactly the order above.
        query["vnp_SecureHash"] = Utils.HmacSHA512(secret, string.Join('|', query.Values));
        return query;
    }

    private static readonly string[] SignedReplyFields =
    [
        "vnp_ResponseId", "vnp_Command", "vnp_ResponseCode", "vnp_Message", "vnp_TmnCode", "vnp_TxnRef", "vnp_Amount",
        "vnp_BankCode", "vnp_PayDate", "vnp_TransactionNo", "vnp_TransactionType", "vnp_TransactionStatus",
        "vnp_OrderInfo", "vnp_PromotionCode", "vnp_PromotionAmount"
    ];

    internal static string SignReply(Func<string, string> field, string secret) =>
        Utils.HmacSHA512(secret, string.Join('|', SignedReplyFields.Select(field)));

    private static bool HasValidSignature(JsonElement reply, string secret) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(SignReply(name => Field(reply, name), secret)),
            Encoding.ASCII.GetBytes(Field(reply, "vnp_SecureHash").ToLowerInvariant()));

    private static string CleanDiagnosticText(string value, string secret, int maxLength)
    {
        var singleLine = string.Concat(value.Where(c => !char.IsControl(c) && c is not ('\u2028' or '\u2029')));
        // A provider error can echo the request's credentials in otherwise diagnostic text.
        var redacted = singleLine.Replace(secret, "[redacted]", StringComparison.Ordinal);
        redacted = Regex.Replace(redacted, "[0-9a-fA-F]{128,}", "[redacted]");
        return redacted[..Math.Min(redacted.Length, maxLength)];
    }

    private static string Field(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => ""
        } : "";
}
