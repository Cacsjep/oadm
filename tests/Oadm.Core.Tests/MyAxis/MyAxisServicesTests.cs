using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

using Oadm.Core.Auth;
using Oadm.Core.MyAxis;
using Oadm.Core.Persistence;
using Oadm.Core.Security;
using Oadm.Core.Tests.Persistence;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;
using Oadm.Tests.Shared;

namespace Oadm.Core.Tests.MyAxis;

/// <summary>
/// The host's calls of the Virtual Loan Tool and Developer Mode (docs/spec/development-center.md, docs/spec/myaxis.md rules
/// 4 and 5): only the allowed services get the one session cookie, a refused session expires the sign-in like the downloads,
/// the partner service first and the community one after a refusal, Axis's refusals, size and time limits, the audit without
/// secrets, and the add of a loan camera with the loan's own login.
/// </summary>
public sealed class MyAxisServicesTests : IAsyncLifetime, IDisposable
{
    private const string Oak = "OAK-very-secret-0123";
    private const string Serial = "ACCC8E012345";
    private static readonly byte[] App = [0x1f, 0x8b, 8, 0, 1, 2, 3, 4];

    private static readonly string Loans = """
        {"success":true,"data":[
          {"id":11,"status":1,"loan_start":"2026-11-02T08:00:00.000Z","loan_end":"2026-11-02T20:00:00.000Z","username":"VLTuser","password":"Loan-Pass-77","selected_firmware":"12.7.53",
           "loanable":{"id":851,"model":"AXIS M3138-LVE","type":"Network Camera","internal_ip":"10.20.41.10:13108","image_url":"images/devices/AXIS_M3138-LVE.png"}},
          {"id":12,"status":4,"loan_start":"2026-11-03T08:00:00.000Z","loan_end":"2026-11-03T20:00:00.000Z","username":"VLTuser","password":"Loan-Pass-88","selected_firmware":"12.7.53",
           "loanable":{"id":852,"model":"AXIS P1377-LE","internal_ip":"10.20.41.10:11075"}}
        ]}
        """;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeAxisCom _axis = new();
    private readonly RecordingAdder _cameras = new();
    private TestDatabase _db = null!;
    private MyAxisSessionStore _sessions = null!;
    private AxisServiceClient _client = null!;
    private MyAxisServices _services = null!;
    private Guid _anna;
    private Guid _ben;

    private static CancellationToken Ct => CancellationToken.None;

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        _sessions = new MyAxisSessionStore(_db.Get<IDbContextFactory<OadmDbContext>>(), _db.Get<CredentialProtector>(), _time);
        _anna = (await _db.Get<UserStore>().AddAsync("anna", "a-long-password-1", BuiltInRoles.OperatorId, Ct)).Id;
        _ben = (await _db.Get<UserStore>().AddAsync("ben", "a-long-password-1", BuiltInRoles.OperatorId, Ct)).Id;
        await _sessions.SaveAsync(_anna, FakeAxisCom.Session, Ct);
        _axis.Respond = (request, _) => Task.FromResult(Answer(request));
        _client = new AxisServiceClient(_axis, _time);
        _services = new MyAxisServices(_sessions, _client, _db.Get<AuditLog>(), () => _cameras, _time);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _db.DisposeAsync();
    }

    public void Dispose() => _axis.Dispose();

    private Task<(IAxisLoans Loans, IAxisDeveloperMode DeveloperMode)> AnnaAsync() => _services.ForUserAsync(_anna, "anna", "10.0.0.5", Ct);

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage EapFile(string name = "developer_mode.eap")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(App) };
        response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = name };
        return response;
    }

    /// <summary>The loan tool and the community service answer; the partner service refuses the session (not a TIP partner).</summary>
    private static HttpResponseMessage Answer(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        if (uri.Host == AxisServiceUrls.DeveloperModePartner.Host)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        return uri.AbsolutePath switch
        {
            "/partner_pages/adp_virtual_loan_tool/api/user/loans" when request.Method == HttpMethod.Get => Json(Loans),
            "/partner_pages/adp_virtual_loan_tool/api/user/loans" => Json(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MyAxis", "vlt_post_loans_hours.json"))),
            "/partner_pages/adp_virtual_loan_tool/api/user/loans/11/cancel" => Json("""{"success":true}"""),
            "/partner_pages/adp_virtual_loan_tool/api/user/devices" => Json(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MyAxis", "vlt_get_devices_without_portcast_device.json"))),
            "/ebizz-acap-community-web/api/developermode/validateoak" => Json("""{"success":true}"""),
            "/ebizz-acap-community-web/api/developermode/device" => EapFile(),
            "/ebizz-acap-community-web/api/developermode/manifestinfo" => Json("""{"success":true,"data":{"vendorId":"4711"}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private async Task<IReadOnlyList<AuditRecord>> AuditAsync() => (await _db.Get<AuditLog>().ListAsync(100, 0, Ct)).Entries;

    [Theory]
    [InlineData("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/user/loans", true)]
    [InlineData("https://acap-sp-ext-api.axis.com/ebizz-acap-web/api/developermode/device", true)]
    [InlineData("https://acap-community.axis.com/ebizz-acap-community-web/api/developermode/validateoak", true)]
    [InlineData("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/", false)]
    [InlineData("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/../../en-us/", false)]
    [InlineData("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/user/%2e%2e/x", false)]
    [InlineData("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/user/loans?x=1", false)]
    [InlineData("http://www.axis.com/partner_pages/adp_virtual_loan_tool/api/user/loans", false)]
    [InlineData("https://www.axis.com:8443/partner_pages/adp_virtual_loan_tool/api/user/loans", false)]
    [InlineData("https://user@www.axis.com/partner_pages/adp_virtual_loan_tool/api/user/loans", false)]
    [InlineData("https://acap-sp-ext-api.axis.com/ebizz-acap-community-web/api/developermode/device", false)]
    [InlineData("https://acap-sp-ext-api.axis.com/ebizz-acap-web/api/other", false)]
    [InlineData("https://www.axis.com/ftp/pub_soft/MPQT/x.bin", false)]
    [InlineData("https://axis.com.example.com/partner_pages/adp_virtual_loan_tool/api/user/loans", false)]
    public void OnlyTheLoanToolAndTheDeveloperModeServicesAreAllowed(string url, bool allowed)
    {
        Assert.Equal(allowed, AxisServiceUrls.IsAllowed(new Uri(url)));
    }

    [Fact]
    public async Task AUrlOutsideTheServicesIsRefusedAndNothingIsSent()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _client.SendAsync(HttpMethod.Get, new Uri("https://www.axis.com/en-us/"), FakeAxisCom.Session, null, 1000, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _client.SendAsync(HttpMethod.Get, new Uri(AxisServiceUrls.LoanTool, "user/loans"), "a=b\r\nX-Other: 1", null, 1000, Ct));
        Assert.Empty(_axis.Requests);
    }

    [Fact]
    public async Task WithoutASessionEveryCallAsksToSignInAndNothingIsSent()
    {
        var (loans, developerMode) = await _services.ForUserAsync(_ben, "ben", string.Empty, Ct);

        Assert.False(loans.HasSession);
        Assert.False(developerMode.HasSession);
        var error = await Assert.ThrowsAsync<AxisServiceException>(() => loans.LoansAsync(Ct));
        Assert.Equal(AxisServiceTexts.SignIn, error.Message);
        Assert.False(error.SignInExpired);
        await Assert.ThrowsAsync<AxisServiceException>(() => developerMode.GetAppAsync(Serial, Oak, Ct));
        Assert.Empty(_axis.Requests);
    }

    [Fact]
    public async Task TheLoansGoToTheLoanToolWithTheOneSessionCookieAndNeverHoldThePassword()
    {
        var (loans, _) = await AnnaAsync();
        Assert.True(loans.HasSession);

        var list = await loans.LoansAsync(Ct);

        Assert.Equal([11, 12], list.Select(l => l.Id));
        Assert.Equal(43108, list[0].HttpsPort);
        Assert.Equal(AxisLoanStatus.Scheduled, list[1].Status);
        var request = Assert.Single(_axis.Requests);
        Assert.Equal(new Uri("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/user/loans"), request.Uri);
        Assert.Equal(FakeAxisCom.Session, request.Cookie);
        Assert.DoesNotContain(list, l => l.ToString().Contains("Loan-Pass", StringComparison.Ordinal));
        Assert.Equal(5, Assert.Single(await loans.ProductsAsync(Ct)).Id);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, null)]
    [InlineData(HttpStatusCode.Found, "https://www.axis.com/login?return=x")]
    public async Task ARefusedSessionExpiresTheSignInLikeTheDownloads(HttpStatusCode status, string? location)
    {
        _axis.Respond = (_, _) => Task.FromResult(location is null ? new HttpResponseMessage(status) : FakeAxisCom.RedirectTo(location));
        var (loans, _) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => loans.LoansAsync(Ct));

        Assert.True(error.SignInExpired);
        Assert.Equal(AxisServiceTexts.Expired, error.Message);
        Assert.False(loans.HasSession);
        Assert.False(await _sessions.HasSessionAsync(_anna, Ct));
        Assert.True((await _sessions.GetStateAsync(_anna, Ct)).Expired);
    }

    [Fact]
    public async Task ALostConnectionToThePartnerServiceTriesTheCommunityOne()
    {
        _axis.Respond = (request, _) => request.RequestUri!.Host == "acap-sp-ext-api.axis.com"
            ? throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely.")
            : Task.FromResult(Answer(request));
        var (_, developerMode) = await AnnaAsync();

        Assert.Equal("4711", await developerMode.VendorIdAsync(Ct));
        Assert.True(await _sessions.HasSessionAsync(_anna, Ct));
    }

    [Fact]
    public async Task ALostConnectionAndARefusalNeverExpireTheSignIn()
    {
        _axis.Respond = (request, _) => request.RequestUri!.Host == "acap-sp-ext-api.axis.com"
            ? throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely.")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var (_, developerMode) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => developerMode.VendorIdAsync(Ct));

        Assert.False(error.SignInExpired);
        Assert.Equal("Axis could not be reached: the connection was lost.", error.Message);
        Assert.True(await _sessions.HasSessionAsync(_anna, Ct));
    }

    [Fact]
    public async Task AForbiddenServiceSaysSoAndKeepsTheSignIn()
    {
        _axis.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        var (loans, developerMode) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => loans.LoansAsync(Ct));
        Assert.Equal(AxisServiceTexts.NoAccess, error.Message);
        Assert.False(error.SignInExpired);

        await Assert.ThrowsAsync<AxisServiceException>(() => developerMode.VendorIdAsync(Ct)); // partner and community refuse
        Assert.True(await _sessions.HasSessionAsync(_anna, Ct));
        Assert.False((await _sessions.GetStateAsync(_anna, Ct)).Expired);
    }

    [Fact]
    public async Task AnotherErrorSaysWhatAxisAnsweredAndKeepsTheSignIn()
    {
        _axis.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var (loans, _) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => loans.LoansAsync(Ct));

        Assert.Equal("Axis could not be reached: axis.com answered 500.", error.Message);
        Assert.False(error.SignInExpired);
        Assert.True(await _sessions.HasSessionAsync(_anna, Ct));
    }

    [Fact]
    public async Task ATooLargeAnswerIsNotRead()
    {
        _axis.Respond = (_, _) => Task.FromResult(Json(new string(' ', AxisServiceClient.MaxJsonBytes + 1)));
        var (loans, _) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => loans.LoansAsync(Ct));

        Assert.StartsWith("Axis could not be reached:", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAnswerThatNeverComesTimesOut()
    {
        _axis.Respond = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        var (loans, _) = await AnnaAsync();

        var call = loans.LoansAsync(Ct);
        await Eventually.TrueAsync(() => _axis.Requests.Count == 1, "the request was sent");
        _time.Advance(AxisServiceClient.RequestTimeout);

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => call.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(AxisServiceMessages.NotReached("no answer in time"), error.Message);
    }

    [Fact]
    public async Task ALoanIsAskedWithTheChosenTermsAndAudited()
    {
        string? body = null;
        _axis.Respond = async (request, ct) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                body = await request.Content!.ReadAsStringAsync(ct);
            }

            return Answer(request);
        };
        var (loans, _) = await AnnaAsync();

        var loan = await loans.CreateAsync(new AxisLoanRequest(5, "11.11.169", _time.GetUtcNow().AddMinutes(-1), 2, AxisLoanUnit.Hours, "ACAP test"), Ct);

        Assert.Equal(12345, loan.Id);
        Assert.Equal(
            """{"reason":"ACAP test","loan_start":"2026-11-02T09:00:00.000Z","loan_end":"2026-11-02T11:00:00.000Z","loanable_id":5,"selected_firmware":"11.11.169","time_option":"hours"}""",
            body);
        var entry = Assert.Single(await AuditAsync(), e => e.Action == AuditActions.LoanCreated);
        Assert.Equal("anna", entry.UserName);
        Assert.Equal("10.0.0.5", entry.ClientAddress);
        Assert.Equal("AXIS P1377-LE", entry.Target);
        Assert.DoesNotContain("Redacted1", entry.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ALoanOfDaysEndsThatManyDaysLaterAndBadTermsAreRefused()
    {
        var now = _time.GetUtcNow();
        var body = MyAxisServices.LoanBody(new AxisLoanRequest(5, "12.7.53", now.AddHours(3), 1, AxisLoanUnit.Days, "Other: demo"), now);

        Assert.Contains("\"loan_start\":\"2026-11-02T12:00:00.000Z\"", body, StringComparison.Ordinal);
        Assert.Contains("\"loan_end\":\"2026-11-03T12:00:00.000Z\"", body, StringComparison.Ordinal);
        Assert.Contains("\"time_option\":\"days\"", body, StringComparison.Ordinal);
        Assert.ThrowsAny<ArgumentException>(() => MyAxisServices.LoanBody(new AxisLoanRequest(5, "12.7.53", now, 0, AxisLoanUnit.Hours, "ACAP test"), now));
        Assert.ThrowsAny<ArgumentException>(() => MyAxisServices.LoanBody(new AxisLoanRequest(5, " ", now, 1, AxisLoanUnit.Hours, "ACAP test"), now));
        Assert.ThrowsAny<ArgumentException>(() => MyAxisServices.LoanBody(new AxisLoanRequest(5, "12.7.53", now, 1, AxisLoanUnit.Hours, ""), now));
        Assert.ThrowsAny<ArgumentException>(() => MyAxisServices.LoanBody(new AxisLoanRequest(0, "12.7.53", now, 1, AxisLoanUnit.Hours, "ACAP test"), now));
    }

    [Fact]
    public async Task ReturnAndThePasswordAreAuditedWithoutThePassword()
    {
        var (loans, _) = await AnnaAsync();

        await loans.ReturnAsync(11, Ct);
        var password = await loans.PasswordAsync(11, Ct);

        Assert.Equal("Loan-Pass-77", password);
        Assert.Contains(_axis.Requests, r => r.Method == HttpMethod.Post && r.Uri.AbsolutePath.EndsWith("/user/loans/11/cancel", StringComparison.Ordinal));
        var audit = await AuditAsync();
        Assert.Contains(audit, e => e.Action == AuditActions.LoanReturned && e.UserName == "anna");
        Assert.Contains(audit, e => e.Action == AuditActions.LoanPasswordRead && e.Target.Contains("AXIS M3138-LVE", StringComparison.Ordinal));
        Assert.DoesNotContain(audit, e => (e.Target + e.Detail).Contains("Loan-Pass", StringComparison.Ordinal));
        Assert.Equal(AxisServiceMessages.LoanNotFound, (await Assert.ThrowsAsync<AxisServiceException>(() => loans.PasswordAsync(99, Ct))).Message);
    }

    [Fact]
    public async Task TheCameraOfAnActiveLoanIsAddedWithTheLoansHttpsAddressLoginAndRtspPort()
    {
        var (loans, _) = await AnnaAsync();

        var outcome = await loans.AddToOadmAsync(11, ["Virtual Loan"], "Virtual Loan", Ct);

        Assert.Same(_cameras.Outcome, outcome);
        var (camera, tags, source, user) = Assert.Single(_cameras.Calls);
        Assert.Equal(new LoanCamera("https://195.60.68.14:43108", "VLTuser", "Loan-Pass-77", 33108), camera);
        Assert.Equal(["Virtual Loan"], tags);
        Assert.Equal(("Virtual Loan", "anna"), (source, user));
        Assert.DoesNotContain("Loan-Pass", new LoanCamera("a", "b", "Loan-Pass-77", 1).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALoanThatIsNotReadyIsNotAdded()
    {
        var (loans, _) = await AnnaAsync();

        var outcome = await loans.AddToOadmAsync(12, [], "Virtual Loan", Ct);

        Assert.Equal(DeviceAutoAddResult.Unreachable, outcome.Result);
        Assert.Equal(AxisServiceMessages.LoanNotReady, outcome.Message);
        Assert.Empty(_cameras.Calls);
    }

    [Fact]
    public async Task TheAppDownloadAcceptsAFileAnswer()
    {
        string? accept = null;
        _axis.Respond = (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/device", StringComparison.Ordinal))
            {
                accept = request.Headers.Accept.ToString();
            }

            return Task.FromResult(Answer(request));
        };
        var (_, developerMode) = await AnnaAsync();

        await developerMode.GetAppAsync(Serial, Oak, Ct);

        // Axis answers 406 to a download that accepts JSON only (first real run, 2026-12-12).
        Assert.NotNull(accept);
        Assert.Contains("*/*", accept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeveloperModeTriesThePartnerServiceFirstThenTheCommunityOneAndKeepsIt()
    {
        string? validated = null;
        _axis.Respond = async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/validateoak", StringComparison.Ordinal) && request.RequestUri.Host != AxisServiceUrls.DeveloperModePartner.Host)
            {
                validated = await request.Content!.ReadAsStringAsync(ct);
            }

            return Answer(request);
        };
        var (_, developerMode) = await AnnaAsync();

        var app = await developerMode.GetAppAsync("ac:cc:8e:01:23:45", Oak, Ct);

        Assert.Equal("developer_mode.eap", app.FileName);
        Assert.Equal(App, app.Content);
        Assert.Equal($$"""{"serial":"{{Serial}}","oak":"{{Oak}}"}""", validated);
        Assert.Equal(
            ["acap-sp-ext-api.axis.com/validateoak", "acap-community.axis.com/validateoak", "acap-community.axis.com/device"],
            _axis.Requests.Select(r => r.Uri.Host + "/" + r.Uri.Segments[^1]));
        Assert.All(_axis.Requests, r => Assert.Equal(FakeAxisCom.Session, r.Cookie));

        Assert.Equal("4711", await developerMode.VendorIdAsync(Ct));
        Assert.Equal("acap-community.axis.com", _axis.Requests[^1].Uri.Host); // the service that took the session first

        var entry = Assert.Single(await AuditAsync(), e => e.Action == AuditActions.DeveloperModeRequested);
        Assert.Equal(Serial, entry.Target);
        Assert.DoesNotContain(await AuditAsync(), e => (e.Target + e.Detail).Contains(Oak, StringComparison.Ordinal));
        Assert.True(await _sessions.HasSessionAsync(_anna, Ct));
    }

    [Fact]
    public async Task WhenBothDeveloperModeServicesRefuseTheSessionTheSignInExpired()
    {
        _axis.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var (_, developerMode) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => developerMode.GetAppAsync(Serial, Oak, Ct));

        Assert.True(error.SignInExpired);
        Assert.Equal(2, _axis.Requests.Count);
        Assert.False(developerMode.HasSession);
        Assert.True((await _sessions.GetStateAsync(_anna, Ct)).Expired);
    }

    [Fact]
    public async Task AxisRefusingTheKeyGetsNoAppAndSaysAxissMessage()
    {
        _axis.Respond = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/validateoak", StringComparison.Ordinal)
            ? Json("""{"success":false,"message":"The OAK does not match the serial number."}""")
            : Answer(request));
        var (_, developerMode) = await AnnaAsync();

        var error = await Assert.ThrowsAsync<AxisServiceException>(() => developerMode.GetAppAsync(Serial, Oak, Ct));

        Assert.Equal("Axis refused the request: The OAK does not match the serial number.", error.Message);
        Assert.DoesNotContain(_axis.Requests, r => r.Uri.AbsolutePath.EndsWith("/device", StringComparison.Ordinal));
        Assert.DoesNotContain(await AuditAsync(), e => e.Action == AuditActions.DeveloperModeRequested);
    }

    [Fact]
    public async Task SomethingThatIsNotAnAppIsRefusedAndAStrangeFileNameIsReplaced()
    {
        _axis.Respond = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/device", StringComparison.Ordinal)
            ? Json("<html>not an app</html>")
            : Answer(request));
        var (_, developerMode) = await AnnaAsync();

        Assert.Equal(AxisServiceMessages.NoApp, (await Assert.ThrowsAsync<AxisServiceException>(() => developerMode.GetAppAsync(Serial, Oak, Ct))).Message);
        Assert.Equal("developer_mode_" + Serial + ".eap", MyAxisServices.SafeAppName("../../evil.eap", Serial));
        Assert.Equal("developer_mode_" + Serial + ".eap", MyAxisServices.SafeAppName("app.sh", Serial));
        Assert.Equal("Developer_Mode_1.0.eap", MyAxisServices.SafeAppName("Developer_Mode_1.0.eap", Serial));
    }

    [Theory]
    [InlineData("ACCC8E01234", Oak)]
    [InlineData("ACCC8E01234Z", Oak)]
    [InlineData(Serial, "")]
    [InlineData(Serial, "bad\"key")]
    public async Task AnInvalidSerialOrKeyIsRefusedBeforeAxisIsAsked(string serial, string oak)
    {
        var (_, developerMode) = await AnnaAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => developerMode.GetAppAsync(serial, oak, Ct));
        Assert.Empty(_axis.Requests);
    }

    private sealed class RecordingAdder : ILoanCameraAdder
    {
        public DeviceAutoAddOutcome Outcome { get; } = new(DeviceAutoAddResult.Added, Guid.NewGuid(), "Added");

        public System.Collections.Concurrent.ConcurrentQueue<(LoanCamera Camera, IReadOnlyList<string> Tags, string Source, string User)> Calls { get; } = new();

        public Task<DeviceAutoAddOutcome> AddLoanCameraAsync(LoanCamera camera, IReadOnlyList<string> tags, string source, string userName, CancellationToken ct)
        {
            Calls.Enqueue((camera, tags, source, userName));
            return Task.FromResult(Outcome);
        }
    }
}
