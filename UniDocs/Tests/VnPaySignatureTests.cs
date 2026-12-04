using UniDocs.Services;
using Xunit;

namespace UniDocs.Tests;

public sealed class VnPaySignatureTests
{
    private const string FixtureMaterial = "fixture-signing-material";
    private const string FixtureSignature = "5295e93510481a5b778a94f7050936aa87398d4dcc3719b9fc76791f8eb1811a4b4f00b4bd3e978b162ca879b5f18611990b12e21a7b0e924e836e93bf5c95e5";

    [Fact]
    public void AcceptsSignedFieldsInAnyOrderAndIgnoresSignatureMetadata()
    {
        var payment = CreateResponse();
        payment.AddResponseData("vnp_SecureHashType", "HmacSHA512");
        payment.AddResponseData("vnp_SecureHash", FixtureSignature);

        Assert.True(payment.ValidateSignature(FixtureSignature.ToUpperInvariant(), FixtureMaterial));
        Assert.Equal(FixtureSignature, payment.GetResponseData("vnp_SecureHash"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData(FixtureSignature)]
    public void RejectsMalformedSignaturesAndChangedAmounts(string signature)
    {
        var payment = CreateResponse("11900000");
        Assert.False(payment.ValidateSignature(signature, FixtureMaterial));
    }

    private static VnPayLibrary CreateResponse(string amount = "4900000")
    {
        var payment = new VnPayLibrary();
        payment.AddResponseData("vnp_TxnRef", "demoreference");
        payment.AddResponseData("vnp_OrderInfo", "Synthetic order");
        payment.AddResponseData("vnp_Amount", amount);
        return payment;
    }
}
