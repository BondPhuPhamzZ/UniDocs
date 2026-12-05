namespace UniDocs.Models;

public sealed class VnPayOrder
{
    public string Reference { get; set; } = "";
    public int UserId { get; set; }
    public string MerchantCode { get; set; } = "";
    public long AmountInMinorUnits { get; set; }
    public int VipMonths { get; set; }
    // Null for orders created before this column existed.
    public DateTime? CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public bool Succeeded { get; set; }
    public string? GatewayTransactionNo { get; set; }
}
