using Oadm.Core.MyAxis;
using Oadm.Sdk.Plugins;

namespace Oadm.Core.Tests.MyAxis;

/// <summary>
/// The answers of the Virtual Loan Tool and Developer Mode (docs/spec/development-center.md "Axis services"): recorded
/// answers (Fixtures/MyAxis, from rs4a), the port rule of <c>internal_ip</c>, refusals and the unknown shape of the vendor ID.
/// </summary>
public sealed class AxisLoanJsonTests
{
    private static readonly DateTimeOffset Now = new(2025, 10, 2, 12, 0, 0, TimeSpan.Zero);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MyAxis", name));

    [Theory]
    [InlineData("10.20.41.10:11060", 11060, 41060, 31060, 21060)]
    [InlineData("10.20.41.10:13108", 13108, 43108, 33108, 23108)]
    [InlineData("10.20.41.10:41060", 11060, 41060, 31060, 21060)]
    public void ThePortsComeFromTheFirstDigitOfTheInternalPort(string internalIp, int http, int https, int rtsp, int ssh)
    {
        Assert.Equal(new AxisLoanPorts(http, https, rtsp, ssh), AxisLoanPorts.Parse(internalIp));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("10.20.41.10")]
    [InlineData("10.20.41.10:bogus")]
    [InlineData("10.20.41.10:1060")]
    [InlineData("10.20.41.10:-11060")]
    public void AnInternalIpWithoutAFiveDigitPortHasNoPorts(string? internalIp)
    {
        Assert.Null(AxisLoanPorts.Parse(internalIp));
    }

    [Fact]
    public void TheProductsAreReadWithTheirVersionsAndImage()
    {
        var product = Assert.Single(AxisLoanJson.ParseProducts(Fixture("vlt_get_devices_without_portcast_device.json"), Now));

        Assert.Equal(5, product.Id);
        Assert.Equal("AXIS P1377-LE", product.Model);
        Assert.Equal("Network Camera", product.Type);
        Assert.Equal("11.11.169", product.AxisOs);
        Assert.Equal(["9.80.105", "10.12.300", "11.11.169"], product.AxisOsVersions);
        Assert.Equal("ARTPEC-7", product.Platform);
        Assert.Equal("armv7hf", product.Architecture);
        Assert.Equal("2592x1944", product.Resolution);
        Assert.False(product.SdCard);
        Assert.Null(product.AudioIn);
        Assert.Equal(2020, product.ReleaseYear);
        Assert.True(product.Available);
        Assert.Null(product.AvailableAt);
        Assert.Equal("https://www.axis.com/partner_pages/adp_virtual_loan_tool/images/devices/AXIS_P1377-LE.png", product.ImageUrl);

        var ptz = Assert.Single(AxisLoanJson.ParseProducts(Fixture("vlt_get_devices_with_portcast_device.json"), Now));
        Assert.Equal("PTZ Camera", ptz.Type);
        Assert.True(ptz.SdCard);
    }

    [Fact]
    public void ABookedProductIsAvailableAtItsNextFreeTime()
    {
        const string json = """
            {"success":true,"data":[{"id":7,"model":"AXIS M3138-LVE","status":3,"available_fw_versions":"","booked":["2025-10-02T10:00:00.000Z","2025-10-02T20:00:00.000Z","2025-10-03T08:00:00.000Z"],"image_url":"https://evil.example.com/x.png"}]}
            """;

        var product = Assert.Single(AxisLoanJson.ParseProducts(json, Now));

        Assert.False(product.Available);
        Assert.Equal(new DateTimeOffset(2025, 10, 2, 20, 0, 0, TimeSpan.Zero), product.AvailableAt);
        Assert.Empty(product.AxisOsVersions);
        Assert.Null(product.ImageUrl); // only images of axis.com
    }

    [Fact]
    public void TheLoansAreReadWithTheirAddressPortsAndPasswordInTheHostOnly()
    {
        var found = Assert.Single(AxisLoanJson.ParseLoans(Fixture("vlt_get_loans_non_empty.json")));
        var loan = found.Loan;

        Assert.Equal(12345, loan.Id);
        Assert.Equal(1234, loan.ProductId);
        Assert.Equal("AXIS Q8752-E", loan.Model);
        Assert.Equal("Bispectral Zoom PTZ Camera", loan.Type);
        Assert.Equal("11.11.169", loan.AxisOs);
        Assert.Equal(AxisLoanStatus.Active, loan.Status);
        Assert.Equal(new DateTimeOffset(2025, 10, 4, 10, 42, 29, TimeSpan.Zero), loan.Start);
        Assert.Equal(new DateTimeOffset(2025, 10, 4, 11, 42, 29, TimeSpan.Zero), loan.End);
        Assert.Equal("195.60.68.14", loan.Host);
        Assert.Equal((13108, 43108, 33108, 23108), (loan.HttpPort, loan.HttpsPort, loan.RtspPort, loan.SshPort));
        Assert.Equal("VLTuser", loan.UserName);
        Assert.Equal("Redacted1", found.Password);
        Assert.DoesNotContain("Redacted1", loan.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Redacted1", found.ToString(), StringComparison.Ordinal);

        Assert.Empty(AxisLoanJson.ParseLoans(Fixture("vlt_get_loans_empty.json")));
        Assert.Equal("Radar", Assert.Single(AxisLoanJson.ParseLoans(Fixture("vlt_get_loans_radar.json"))).Loan.Type);
    }

    [Theory]
    [InlineData("vlt_post_loans_hours.json", 5, 41075)]
    [InlineData("vlt_post_loans_days.json", 184, 41060)]
    public void TheNewLoanIsRead(string fixture, int productId, int httpsPort)
    {
        var created = AxisLoanJson.ParseNewLoan(Fixture(fixture));

        Assert.Equal(12345, created.Loan.Id);
        Assert.Equal(productId, created.Loan.ProductId);
        Assert.Equal(httpsPort, created.Loan.HttpsPort);
        Assert.Equal(string.Empty, created.Loan.Type); // the answer of a new loan has no type
        Assert.Equal("Redacted1", created.Password);
    }

    [Fact]
    public void AnUnknownStatusKeepsItsNumber()
    {
        var loan = Assert.Single(AxisLoanJson.ParseLoans("""{"success":true,"data":[{"id":1,"status":9,"loanable":{}}]}""")).Loan;

        Assert.Equal(9, (int)loan.Status);
        Assert.Equal(0, loan.HttpsPort);
    }

    [Fact]
    public void ARefusalSaysAxissMessageAndAnUnreadableAnswerSaysSo()
    {
        AxisLoanJson.RequireSuccess(Fixture("vlt_post_cancel.json"));

        var refused = Assert.Throws<AxisServiceException>(() => AxisLoanJson.RequireSuccess("""{"success":false,"message":"Device is not available"}"""));
        Assert.Equal("Axis refused the request: Device is not available.", refused.Message);
        Assert.False(refused.SignInExpired);
        Assert.Equal(AxisServiceMessages.Refused(null), Assert.Throws<AxisServiceException>(() => AxisLoanJson.ParseLoans("""{"success":false}""")).Message);

        Assert.Equal(AxisServiceMessages.Unreadable, Assert.Throws<AxisServiceException>(() => AxisLoanJson.ParseLoans("<html>login</html>")).Message);
        Assert.Equal(AxisServiceMessages.Unreadable, Assert.Throws<AxisServiceException>(() => AxisLoanJson.ParseLoans("""{"success":true,"data":{}}""")).Message);
        Assert.Equal(AxisServiceMessages.Unreadable, Assert.Throws<AxisServiceException>(() => AxisLoanJson.ParseLoans("""{"data":[]}""")).Message);
    }

    /// <summary>The shape of <c>manifestinfo</c> is not known yet (docs/spec/development-center.md "Open"): every likely one is read.</summary>
    [Theory]
    [InlineData("""{"success":true,"data":{"vendorId":"12345"}}""", "12345")]
    [InlineData("""{"success":true,"data":{"vendor_id":4711}}""", "4711")]
    [InlineData("""{"vendorID":"ABC-1"}""", "ABC-1")]
    [InlineData("""{"success":true,"data":{"manifest":{"acapPackageConf":{"setup":{"vendorId":"77"}}}}}""", "77")]
    [InlineData("""{"success":true,"data":[{"Vendor Id":"9"}]}""", "9")]
    [InlineData("""{"success":true,"data":"5678"}""", "5678")]
    [InlineData("\"5678\"", "5678")]
    [InlineData("5678", "5678")]
    [InlineData("""{"success":true,"data":{"vendor":"Axis"}}""", null)]
    [InlineData("""{"success":false,"data":{"vendorId":"1"}}""", null)]
    [InlineData("<html>", null)]
    public void TheVendorIdIsFoundInAnyLikelyShape(string json, string? expected)
    {
        Assert.Equal(expected, AxisLoanJson.ParseVendorId(json));
    }
}
