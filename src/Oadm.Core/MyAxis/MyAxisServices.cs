using System.Globalization;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Oadm.Core.Auth;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

namespace Oadm.Core.MyAxis;

/// <summary>A loan camera to add (<see cref="ILoanCameraAdder"/>). The password is never logged (<see cref="ToString"/>).</summary>
/// <param name="Address">The HTTPS address with its port, <c>https://195.60.68.14:41060</c>.</param>
/// <param name="UserName">The loan's user.</param>
/// <param name="Password">The loan's password.</param>
/// <param name="RtspPort">The forwarded RTSP port.</param>
public sealed record LoanCamera(string Address, string UserName, string Password, int RtspPort)
{
    public override string ToString() => $"LoanCamera {{ Address = {Address}, UserName = {UserName}, RtspPort = {RtspPort} }}";
}

/// <summary>Adds a loan camera like Add manually (the server's add pipeline, docs/spec/development-center.md "Loan cameras in OADM").</summary>
public interface ILoanCameraAdder
{
    /// <summary>
    /// Adds the camera at <see cref="LoanCamera.Address"/> with the loan's login as its own credential (not in the credential
    /// list), the tags (created when missing) and the RTSP port. A device at that address, or with that serial number, keeps
    /// its record (<see cref="DeviceAutoAddResult.AlreadyManaged"/> with its id). Never throws for device errors.
    /// </summary>
    Task<DeviceAutoAddOutcome> AddLoanCameraAsync(LoanCamera camera, IReadOnlyList<string> tags, string source, string userName, CancellationToken ct);
}

/// <summary>The loan and Developer Mode calls of one user (the host builds them per call and per task).</summary>
public interface IAxisServicesSource
{
    /// <summary>The user's loans and Developer Mode with <c>HasSession</c> read now.</summary>
    Task<(IAxisLoans Loans, IAxisDeveloperMode DeveloperMode)> ForUserAsync(Guid userId, string userName, string clientAddress, CancellationToken ct);
}

/// <summary>
/// The host's calls of the Virtual Loan Tool and Developer Mode (docs/spec/development-center.md, docs/spec/myaxis.md rules
/// 4 and 5) with the session of one user: the session never leaves this class except as the <c>Cookie</c> header of
/// <see cref="AxisServiceClient"/>. A refused session (401, 403, a redirect to a login page; for Developer Mode by both
/// services) marks the user's sign-in expired like the AXIS OS downloads. Audited: loan created, loan returned, loan
/// password read, Developer Mode app requested (the user, never a secret, never the key). <c>cameras</c> is read on use (the
/// server's add pipeline needs the task engine, whose tasks need this class).
/// </summary>
public sealed partial class MyAxisServices(
    MyAxisSessionStore sessions,
    AxisServiceClient client,
    AuditLog? audit = null,
    Func<ILoanCameraAdder?>? cameras = null,
    TimeProvider? time = null,
    ILogger<MyAxisServices>? logger = null) : IAxisServicesSource
{
    /// <summary>The longest a loan may be asked for: 255 hours or days (the tool's own limit is lower).</summary>
    public const int MaxCount = 255;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    public async Task<(IAxisLoans Loans, IAxisDeveloperMode DeveloperMode)> ForUserAsync(Guid userId, string userName, string clientAddress, CancellationToken ct)
    {
        var user = new UserState(userId, userName ?? string.Empty, clientAddress ?? string.Empty, await sessions.HasSessionAsync(userId, ct).ConfigureAwait(false));
        return (new UserLoans(this, user), new UserDeveloperMode(this, user));
    }

    // ------------------------------------------------------------------ Virtual Loan Tool

    internal async Task<IReadOnlyList<AxisLoanProduct>> ProductsAsync(UserState user, CancellationToken ct)
    {
        var answer = await LoanCallAsync(user, HttpMethod.Get, "user/devices", null, ct).ConfigureAwait(false);
        return AxisLoanJson.ParseProducts(answer.Text, _time.GetUtcNow());
    }

    internal async Task<IReadOnlyList<AxisLoanWithPassword>> LoansWithPasswordsAsync(UserState user, CancellationToken ct)
    {
        var answer = await LoanCallAsync(user, HttpMethod.Get, "user/loans", null, ct).ConfigureAwait(false);
        return AxisLoanJson.ParseLoans(answer.Text);
    }

    internal async Task<AxisLoan> CreateAsync(UserState user, AxisLoanRequest request, CancellationToken ct)
    {
        var body = LoanBody(request, _time.GetUtcNow());
        var answer = await LoanCallAsync(user, HttpMethod.Post, "user/loans", body, ct).ConfigureAwait(false);
        var loan = AxisLoanJson.ParseNewLoan(answer.Text).Loan;
        await AuditAsync(user, AuditActions.LoanCreated, loan.Model.Length > 0 ? loan.Model : "product " + request.ProductId.ToString(CultureInfo.InvariantCulture),
            string.Create(CultureInfo.InvariantCulture, $"loan {loan.Id}, AXIS OS {request.AxisOs}, {loan.Start:u} to {loan.End:u}")).ConfigureAwait(false);
        return loan;
    }

    internal async Task ReturnAsync(UserState user, int loanId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(loanId, 1);
        var answer = await LoanCallAsync(user, HttpMethod.Post, "user/loans/" + loanId.ToString(CultureInfo.InvariantCulture) + "/cancel", "{}", ct).ConfigureAwait(false);
        AxisLoanJson.RequireSuccess(answer.Text);
        await AuditAsync(user, AuditActions.LoanReturned, "loan " + loanId.ToString(CultureInfo.InvariantCulture), null).ConfigureAwait(false);
    }

    internal async Task<string> PasswordAsync(UserState user, int loanId, CancellationToken ct)
    {
        var loan = await FindLoanAsync(user, loanId, ct).ConfigureAwait(false);
        await AuditAsync(user, AuditActions.LoanPasswordRead, LoanTarget(loan.Loan), null).ConfigureAwait(false);
        return loan.Password;
    }

    internal async Task<DeviceAutoAddOutcome> AddToOadmAsync(UserState user, int loanId, IReadOnlyList<string> tags, string source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (cameras?.Invoke() is not { } adder)
        {
            throw new NotSupportedException(AxisServiceTexts.NotSupported);
        }

        var found = await FindLoanAsync(user, loanId, ct).ConfigureAwait(false);
        var loan = found.Loan;
        if (loan.Status != AxisLoanStatus.Active || loan.HttpsPort == 0 || found.Password.Length == 0 || loan.UserName.Length == 0)
        {
            return new DeviceAutoAddOutcome(DeviceAutoAddResult.Unreachable, null, AxisServiceMessages.LoanNotReady);
        }

        var address = string.Create(CultureInfo.InvariantCulture, $"https://{loan.Host}:{loan.HttpsPort}");
        var camera = new LoanCamera(address, loan.UserName, found.Password, loan.RtspPort);
        return await adder.AddLoanCameraAsync(camera, tags, string.IsNullOrWhiteSpace(source) ? "Virtual Loan" : source.Trim(), user.UserName, ct).ConfigureAwait(false);
    }

    private async Task<AxisLoanWithPassword> FindLoanAsync(UserState user, int loanId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(loanId, 1);
        var loans = await LoansWithPasswordsAsync(user, ct).ConfigureAwait(false);
        return loans.FirstOrDefault(l => l.Loan.Id == loanId) ?? throw new AxisServiceException(AxisServiceMessages.LoanNotFound);
    }

    /// <summary>The body of <c>POST user/loans</c>; <see cref="ArgumentException"/> for a request the tool cannot take.</summary>
    internal static string LoanBody(AxisLoanRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.ProductId, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.Count, MaxCount);
        if (string.IsNullOrWhiteSpace(request.AxisOs) || request.AxisOs.Length > 64 || request.AxisOs.Any(char.IsControl))
        {
            throw new ArgumentException("Choose an AXIS OS version of the product.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500 || request.Reason.Any(char.IsControl))
        {
            throw new ArgumentException("Choose a reason.", nameof(request));
        }

        if (request.Unit is not (AxisLoanUnit.Hours or AxisLoanUnit.Days))
        {
            throw new ArgumentException("The duration is in hours or days.", nameof(request));
        }

        // "Now" from a dialog is a moment old: never a start in the past.
        var start = (request.Start < now ? now : request.Start).ToUniversalTime();
        var end = request.Unit == AxisLoanUnit.Days ? start.AddDays(request.Count) : start.AddHours(request.Count);
        return JsonSerializer.Serialize(new
        {
            reason = request.Reason.Trim(),
            loan_start = Iso(start),
            loan_end = Iso(end),
            loanable_id = request.ProductId,
            selected_firmware = request.AxisOs.Trim(),
            time_option = request.Unit == AxisLoanUnit.Days ? "days" : "hours",
        });
    }

    private static string Iso(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string LoanTarget(AxisLoan loan) =>
        (loan.Model.Length > 0 ? loan.Model + ", " : string.Empty) + "loan " + loan.Id.ToString(CultureInfo.InvariantCulture);

    private async Task<AxisServiceAnswer> LoanCallAsync(UserState user, HttpMethod method, string path, string? body, CancellationToken ct)
    {
        var session = await SessionAsync(user, ct).ConfigureAwait(false);
        var answer = await SendAsync(method, new Uri(AxisServiceUrls.LoanTool, path), session, body, AxisServiceClient.MaxJsonBytes, ct).ConfigureAwait(false);
        await CheckAsync(user, session, answer).ConfigureAwait(false);
        return answer;
    }

    // ------------------------------------------------------------------ Developer Mode

    internal async Task<AxisDeveloperModeApp> GetAppAsync(UserState user, string serial, string oak, CancellationToken ct)
    {
        var normalized = (serial ?? string.Empty).Trim().Replace(":", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (normalized.Length != 12 || !normalized.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("The serial number has 12 hexadecimal digits.", nameof(serial));
        }

        var key = (oak ?? string.Empty).Trim();
        if (key.Length is 0 or > 256 || key.Any(c => char.IsControl(c) || c == '"' || c == '\\'))
        {
            throw new ArgumentException("The owner authentication key is not valid.", nameof(oak));
        }

        var body = JsonSerializer.Serialize(new { serial = normalized, oak = key });
        var validated = await DeveloperModeCallAsync(user, HttpMethod.Post, "validateoak", body, AxisServiceClient.MaxJsonBytes, ct).ConfigureAwait(false);
        RequireNoRefusal(validated);

        var app = await DeveloperModeCallAsync(user, HttpMethod.Post, "device", body, AxisServiceClient.MaxAppBytes, ct).ConfigureAwait(false);
        RequireNoRefusal(app);
        if (app.Body.Length < 2 || app.Body[0] != 0x1f || app.Body[1] != 0x8b)
        {
            throw new AxisServiceException(AxisServiceMessages.NoApp); // an .eap is a gzip'd tar
        }

        var name = SafeAppName(app.FileName, normalized);
        await AuditAsync(user, AuditActions.DeveloperModeRequested, normalized, name).ConfigureAwait(false);
        return new AxisDeveloperModeApp(name, app.Body);
    }

    internal async Task<string?> VendorIdAsync(UserState user, CancellationToken ct)
    {
        var answer = await DeveloperModeCallAsync(user, HttpMethod.Get, "manifestinfo", null, AxisServiceClient.MaxJsonBytes, ct).ConfigureAwait(false);
        return AxisLoanJson.ParseVendorId(answer.Text);
    }

    /// <summary>A JSON answer with <c>success: false</c> is Axis's refusal; any other answer passes.</summary>
    private static void RequireNoRefusal(AxisServiceAnswer answer)
    {
        if (answer.Body.Length == 0 || answer.Body[0] is not ((byte)'{' or (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t'))
        {
            return;
        }

        System.Text.Json.Nodes.JsonObject? envelope;
        try
        {
            envelope = System.Text.Json.Nodes.JsonNode.Parse(answer.Text) as System.Text.Json.Nodes.JsonObject;
        }
        catch (JsonException)
        {
            return;
        }

        if (envelope?["success"] is System.Text.Json.Nodes.JsonValue success && success.TryGetValue<bool>(out var ok) && !ok)
        {
            throw new AxisServiceException(AxisLoanJson.RefusalOf(envelope));
        }
    }

    /// <summary>The app's file name: Axis's when it is a plain <c>.eap</c> name, else one from the serial number.</summary>
    internal static string SafeAppName(string? name, string serial)
    {
        if (!string.IsNullOrWhiteSpace(name) && name.Length <= 128 && name.EndsWith(".eap", StringComparison.OrdinalIgnoreCase)
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') && !name.StartsWith('.'))
        {
            return name;
        }

        return "developer_mode_" + serial + ".eap";
    }

    /// <summary>
    /// One call of the Developer Mode services: the partner service first, the community one when the partner service refuses
    /// the session or its connection fails; the service that took the session is kept for the user's next calls. Both refuse:
    /// the sign-in expired.
    /// </summary>
    private async Task<AxisServiceAnswer> DeveloperModeCallAsync(UserState user, HttpMethod method, string path, string? body, int maxBytes, CancellationToken ct)
    {
        var session = await SessionAsync(user, ct).ConfigureAwait(false);
        Uri[] services = user.DeveloperModeService is { } known
            ? [known, known == AxisServiceUrls.DeveloperModePartner ? AxisServiceUrls.DeveloperModeCommunity : AxisServiceUrls.DeveloperModePartner]
            : [AxisServiceUrls.DeveloperModePartner, AxisServiceUrls.DeveloperModeCommunity];
        AxisServiceAnswer? last = null;
        AxisServiceException? lost = null;
        foreach (var service in services)
        {
            try
            {
                last = await SendAsync(method, new Uri(service, path), session, body, maxBytes, ct).ConfigureAwait(false);
            }
            catch (AxisServiceException ex)
            {
                // The connection failed (the partner service once ended its answer early, 2026-12-13): the other service next.
                lost = ex;
                continue;
            }

            if (last.Answer != AxisAnswer.SignInNeeded)
            {
                user.DeveloperModeService = service;
                break;
            }
        }

        if (last is null || (lost is not null && last.Answer == AxisAnswer.SignInNeeded))
        {
            // Neither answered, or one failed and the other refused: say the connection failed, never expire the sign-in.
            throw lost!;
        }

        await CheckAsync(user, session, last).ConfigureAwait(false);
        return last;
    }

    // ------------------------------------------------------------------ shared

    private async Task<string> SessionAsync(UserState user, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(user.UserId, ct).ConfigureAwait(false);
        user.HasSession = session is not null;
        return session ?? throw new AxisServiceException(AxisServiceTexts.SignIn, signInExpired: false);
    }

    private async Task<AxisServiceAnswer> SendAsync(HttpMethod method, Uri uri, string session, string? body, int maxBytes, CancellationToken ct)
    {
        try
        {
            return await client.SendAsync(method, uri, session, body, maxBytes, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            LogFailed(ex, uri.Host);
            throw new AxisServiceException(AxisServiceMessages.NotReached(ex.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "axis.com was not found",
                HttpRequestError.ConnectionError => "no connection to axis.com",
                HttpRequestError.SecureConnectionError => "no secure connection to axis.com",
                HttpRequestError.ResponseEnded => "the connection was lost",
                HttpRequestError.Unknown when ex.Message.Contains("too large", StringComparison.Ordinal) => "the answer was too large",
                _ => "the connection failed",
            }), inner: ex);
        }
        catch (TimeoutException ex)
        {
            LogFailed(ex, uri.Host);
            throw new AxisServiceException(AxisServiceMessages.NotReached("no answer in time"), inner: ex);
        }
        catch (IOException ex)
        {
            LogFailed(ex, uri.Host);
            throw new AxisServiceException(AxisServiceMessages.NotReached("the connection was lost"), inner: ex);
        }
    }

    /// <summary>
    /// A refused session (401, a login page) marks the sign-in expired; 403 says the account has no access and keeps it; any
    /// other failure says what Axis answered.
    /// </summary>
    private async Task CheckAsync(UserState user, string session, AxisServiceAnswer answer)
    {
        switch (answer.Answer)
        {
            case AxisAnswer.SignInNeeded when answer.StatusCode == (int)System.Net.HttpStatusCode.Forbidden:
                // Forbidden: the account lacks access (a partner service); the sign-in stays for downloads (decision 2026-12-12).
                throw new AxisServiceException(AxisServiceTexts.NoAccess, signInExpired: false);
            case AxisAnswer.SignInNeeded:
                LogExpired(user.UserId);
                user.HasSession = false;
                await sessions.ExpireAsync(user.UserId, session, CancellationToken.None).ConfigureAwait(false);
                throw new AxisServiceException(AxisServiceTexts.Expired, signInExpired: true);
            case AxisAnswer.Failed:
                throw new AxisServiceException(AxisServiceMessages.NotReached(answer.Reason));
        }
    }

    private Task AuditAsync(UserState user, string action, string target, string? detail) =>
        audit is null ? Task.CompletedTask
            : audit.WriteAsync(user.UserName.Length > 0 ? user.UserName : "system", user.ClientAddress, action, target, detail, CancellationToken.None);

    public override string ToString() => nameof(MyAxisServices);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MyAxis: Axis refused the session of user {UserId}; the sign-in has expired")]
    private partial void LogExpired(Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MyAxis: the call to {Host} failed")]
    private partial void LogFailed(Exception ex, string host);

    /// <summary>The user of one call or task: what the last call learned about the session.</summary>
    internal sealed class UserState(Guid userId, string userName, string clientAddress, bool hasSession)
    {
        private volatile bool _hasSession = hasSession;
        private volatile Uri? _developerMode;

        public Guid UserId { get; } = userId;

        public string UserName { get; } = userName;

        public string ClientAddress { get; } = clientAddress;

        public bool HasSession
        {
            get => _hasSession;
            set => _hasSession = value;
        }

        public Uri? DeveloperModeService
        {
            get => _developerMode;
            set => _developerMode = value;
        }

        public override string ToString() => "MyAxis user " + UserId.ToString("D", CultureInfo.InvariantCulture);
    }

    private sealed class UserLoans(MyAxisServices host, UserState user) : IAxisLoans
    {
        public bool HasSession => user.HasSession;

        public Task<IReadOnlyList<AxisLoanProduct>> ProductsAsync(CancellationToken ct) => host.ProductsAsync(user, ct);

        public async Task<IReadOnlyList<AxisLoan>> LoansAsync(CancellationToken ct) =>
            [.. (await host.LoansWithPasswordsAsync(user, ct).ConfigureAwait(false)).Select(l => l.Loan)];

        public Task<AxisLoan> CreateAsync(AxisLoanRequest request, CancellationToken ct) => host.CreateAsync(user, request, ct);

        public Task ReturnAsync(int loanId, CancellationToken ct) => host.ReturnAsync(user, loanId, ct);

        public Task<string> PasswordAsync(int loanId, CancellationToken ct) => host.PasswordAsync(user, loanId, ct);

        public Task<DeviceAutoAddOutcome> AddToOadmAsync(int loanId, IReadOnlyList<string> tags, string source, CancellationToken ct) =>
            host.AddToOadmAsync(user, loanId, tags, source, ct);

        public override string ToString() => "AxisLoans of " + user;
    }

    private sealed class UserDeveloperMode(MyAxisServices host, UserState user) : IAxisDeveloperMode
    {
        public bool HasSession => user.HasSession;

        public Task<AxisDeveloperModeApp> GetAppAsync(string serial, string oak, CancellationToken ct) => host.GetAppAsync(user, serial, oak, ct);

        public Task<string?> VendorIdAsync(CancellationToken ct) => host.VendorIdAsync(user, ct);

        public override string ToString() => "AxisDeveloperMode of " + user;
    }
}
