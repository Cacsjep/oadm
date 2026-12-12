using System.Net.Http.Headers;
using System.Text;

namespace Oadm.Core.MyAxis;

/// <summary>
/// The Axis services besides the downloads that get a user's MyAxis session (docs/spec/myaxis.md rule 4,
/// docs/spec/development-center.md "Axis services"): the Virtual Loan Tool and the two Developer Mode services. Only HTTPS,
/// port 443, exactly these hosts and the paths below their bases.
/// </summary>
public static class AxisServiceUrls
{
    /// <summary>The Virtual Loan Tool's API (<c>user/devices</c>, <c>user/loans</c>, ...).</summary>
    public static readonly Uri LoanTool = new("https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/");

    /// <summary>The page of the Virtual Loan Tool: the product images are relative to it.</summary>
    public static readonly Uri LoanToolPage = new("https://www.axis.com/partner_pages/adp_virtual_loan_tool/");

    /// <summary>Developer Mode of the partner portal (TIP partners), tried first.</summary>
    public static readonly Uri DeveloperModePartner = new("https://acap-sp-ext-api.axis.com/ebizz-acap-web/api/developermode/");

    /// <summary>Developer Mode of the community page, when the partner service refuses the session.</summary>
    public static readonly Uri DeveloperModeCommunity = new("https://acap-community.axis.com/ebizz-acap-community-web/api/developermode/");

    /// <summary>The public address of the loan cameras (their ports are forwarded there).</summary>
    public const string LoanHost = "195.60.68.14";

    private static readonly Uri[] Bases = [LoanTool, DeveloperModePartner, DeveloperModeCommunity];

    /// <summary>
    /// True for an https URL on port 443 of one of the three services' hosts, below that service's base path, without user
    /// info, query, fragment, <c>..</c>, a backslash or an encoded dot, slash or backslash.
    /// </summary>
    public static bool IsAllowed(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return false;
        }

        var original = uri.OriginalString;
        if (original.Contains("..", StringComparison.Ordinal) || original.Contains('\\', StringComparison.Ordinal)
            || original.Contains("%2e", StringComparison.OrdinalIgnoreCase) || original.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || original.Contains("%5c", StringComparison.OrdinalIgnoreCase) || original.Contains('?', StringComparison.Ordinal)
            || original.Contains('#', StringComparison.Ordinal) || original.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        return Bases.Any(b => string.Equals(uri.Host, b.Host, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith(b.AbsolutePath, StringComparison.Ordinal)
            && uri.AbsolutePath.Length > b.AbsolutePath.Length);
    }
}

/// <summary>An answer of an Axis service: how it answered, its body (at most the call's limit) and the file name it gave.</summary>
public sealed record AxisServiceAnswer(AxisAnswer Answer, int StatusCode, byte[] Body, string? FileName)
{
    /// <summary>The body as UTF-8 text.</summary>
    public string Text => Encoding.UTF8.GetString(Body);

    /// <summary>"axis.com answered 500".</summary>
    public string Reason => "axis.com answered " + StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// The HTTP calls to the Axis services of <see cref="AxisServiceUrls"/> with a user's MyAxis session: the session goes as the
/// one <c>Cookie</c> header, only to an allowed URL. The handler keeps no cookies and follows no redirect (the server's
/// <c>AxisComHandler</c>; tests give a fake one). Every call has <see cref="RequestTimeout"/> for the whole answer and a size
/// limit on the body. Never logs a header or a body.
/// </summary>
public sealed class AxisServiceClient : IDisposable
{
    /// <summary>The time an Axis service has for one whole answer.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The largest JSON answer read.</summary>
    public const int MaxJsonBytes = 4 * 1024 * 1024;

    /// <summary>The largest app (<c>.eap</c>) read.</summary>
    public const int MaxAppBytes = 64 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    /// <param name="handler">Must have <c>UseCookies = false</c> and <c>AllowAutoRedirect = false</c>.</param>
    public AxisServiceClient(HttpMessageHandler handler, TimeProvider? time = null, string? userAgent = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _time = time ?? TimeProvider.System;
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        if (!string.IsNullOrWhiteSpace(userAgent))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }
    }

    /// <summary>
    /// Sends one request with the session and reads the answer: the body only of a 2xx answer, at most
    /// <paramref name="maxBytes"/> (<see cref="HttpRequestException"/> above). <see cref="ArgumentException"/> for a URL
    /// outside <see cref="AxisServiceUrls"/> (nothing is sent), <see cref="TimeoutException"/> after
    /// <see cref="RequestTimeout"/>, <see cref="HttpRequestException"/> when the service cannot be reached.
    /// </summary>
    public async Task<AxisServiceAnswer> SendAsync(HttpMethod method, Uri uri, string session, string? jsonBody, int maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrEmpty(session);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        if (!AxisServiceUrls.IsAllowed(uri))
        {
            throw new ArgumentException("Only the Axis loan and Developer Mode services get the MyAxis session.", nameof(uri));
        }

        if (session.Contains('\r', StringComparison.Ordinal) || session.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("The session is not a cookie header.", nameof(session));
        }

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("Cookie", session);
        // JSON first, anything else too: the Developer Mode app (the .eap) is a file, and JSON only gets 406 for it.
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.1));
        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using var timeout = new CancellationTokenSource(RequestTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            var answer = AxisComClient.Classify(response);
            var status = (int)response.StatusCode;
            if (answer != AxisAnswer.Ok)
            {
                return new AxisServiceAnswer(answer, status, [], null);
            }

            if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
            {
                throw new HttpRequestException("The answer of Axis is too large.");
            }

            var body = await ReadAsync(response.Content, maxBytes, linked.Token).ConfigureAwait(false);
            return new AxisServiceAnswer(answer, status, body, FileNameOf(response.Content.Headers.ContentDisposition));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Axis did not answer in time.");
        }
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new HttpRequestException("The answer of Axis is too large.");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }

    /// <summary>The file name of a <c>Content-Disposition</c> header, only its last path part; null when there is none.</summary>
    internal static string? FileNameOf(ContentDispositionHeaderValue? disposition)
    {
        var name = disposition?.FileNameStar ?? disposition?.FileName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        name = name.Trim().Trim('"');
        var slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        name = slash >= 0 ? name[(slash + 1)..] : name;
        return name.Length == 0 ? null : name;
    }

    public void Dispose() => _http.Dispose();

    public override string ToString() => nameof(AxisServiceClient);
}
