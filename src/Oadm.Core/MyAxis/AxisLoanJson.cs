using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Oadm.Sdk.Plugins;

namespace Oadm.Core.MyAxis;

/// <summary>The ports a loan camera is reached on at <see cref="AxisServiceUrls.LoanHost"/>.</summary>
public sealed record AxisLoanPorts(int Http, int Https, int Rtsp, int Ssh)
{
    /// <summary>
    /// The forwards of a loan's <c>internal_ip</c> ("10.20.41.10:11060"): its port with the first digit replaced, 1 HTTP,
    /// 2 SSH, 3 RTSP, 4 HTTPS (11060 -> 41060 HTTPS). Null for anything else (no port, not 5 digits).
    /// </summary>
    public static AxisLoanPorts? Parse(string? internalIp)
    {
        if (string.IsNullOrWhiteSpace(internalIp))
        {
            return null;
        }

        var colon = internalIp.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(internalIp.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return null;
        }

        // Each forward needs 1..6 as its first digit and fits a port only with 5 digits up to 6xxxx.
        if (port is < 10000 or > 65535)
        {
            return null;
        }

        var rest = port % 10000;
        return new AxisLoanPorts(10000 + rest, 40000 + rest, 30000 + rest, 20000 + rest);
    }
}

/// <summary>A loan with its password, only inside the host (never handed to a plugin, never logged).</summary>
internal sealed record AxisLoanWithPassword(AxisLoan Loan, string Password)
{
    public override string ToString() => $"AxisLoanWithPassword {{ Loan = {Loan.Id} }}";
}

/// <summary>
/// The answers of the Virtual Loan Tool and the Developer Mode services (docs/spec/development-center.md "Axis services"):
/// the envelope <c>{ "success": bool, "data": ... }</c> and its data, read defensively (a missing field is empty, an
/// unknown status keeps its number). <see cref="AxisServiceException"/> for a refusal or an answer that is not JSON.
/// </summary>
public static class AxisLoanJson
{
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 32, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The products of <c>GET user/devices</c>; <paramref name="now"/> picks the next free time of a booked product.</summary>
    public static IReadOnlyList<AxisLoanProduct> ParseProducts(string json, DateTimeOffset now)
    {
        var data = Data(json) as JsonArray ?? throw Unreadable();
        var products = new List<AxisLoanProduct>(data.Count);
        foreach (var item in data.OfType<JsonObject>())
        {
            if (Int(item, "id") is not { } id)
            {
                continue;
            }

            var status = Int(item, "status");
            var available = status == 1;
            var booked = item["booked"] is JsonArray times
                ? times.Select(t => Time(t)).Where(t => t is not null && t > now).Select(t => t!.Value).Order().ToList()
                : [];
            products.Add(new AxisLoanProduct(
                id,
                Str(item, "model"),
                Str(item, "type"),
                ImageUrl(StrOrNull(item, "image_url")),
                Str(item, "firmware_version"),
                [.. Str(item, "available_fw_versions").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
                Str(item, "platform"),
                Str(item, "architecture"),
                StrOrNull(item, "resolution"),
                Bool(item, "sdcard") ?? false,
                Bool(item, "audio_in") ?? Bool(item, "audioin") ?? Bool(item, "audio"),
                Int(item, "release_year"),
                available,
                available || booked.Count == 0 ? null : booked[0]));
        }

        return products;
    }

    /// <summary>The loans of <c>GET user/loans</c> with their passwords (host only).</summary>
    internal static IReadOnlyList<AxisLoanWithPassword> ParseLoans(string json)
    {
        var data = Data(json) as JsonArray ?? throw Unreadable();
        var loans = new List<AxisLoanWithPassword>(data.Count);
        foreach (var item in data.OfType<JsonObject>())
        {
            if (LoanOf(item) is { } loan)
            {
                loans.Add(loan);
            }
        }

        return loans;
    }

    /// <summary>The new loan of <c>POST user/loans</c> with its password (host only).</summary>
    internal static AxisLoanWithPassword ParseNewLoan(string json) =>
        (Data(json) is JsonObject item ? LoanOf(item) : null) ?? throw Unreadable();

    /// <summary>Checks the envelope of an answer without data (<c>POST user/loans/{id}/cancel</c>, <c>validateoak</c>).</summary>
    public static void RequireSuccess(string json)
    {
        _ = Envelope(json);
    }

    /// <summary>
    /// The vendor ID of <c>GET manifestinfo</c>; the answer's shape is not known yet: the first string or number of a field
    /// named like "vendorId" (also "vendor_id", "vendor id", any case) at any depth, or the data itself when it is a plain
    /// string. Null when there is none.
    /// </summary>
    public static string? ParseVendorId(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: Options);
        }
        catch (JsonException)
        {
            var plain = json.Trim().Trim('"');
            return plain.Length is > 0 and <= 64 && plain.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? plain : null;
        }

        if (root is JsonValue plainValue)
        {
            return Scalar(plainValue);
        }

        if (root is JsonObject envelope && envelope["success"] is JsonValue success && success.TryGetValue<bool>(out var ok) && !ok)
        {
            return null;
        }

        if (root is JsonObject wrapped && wrapped["data"] is JsonValue dataValue && Scalar(dataValue) is { } direct)
        {
            return direct;
        }

        return FindVendorId(root, 0);
    }

    /// <summary>The text of a refusal: Axis's own message when it gives one, else a general one.</summary>
    internal static string RefusalOf(JsonObject? envelope)
    {
        var message = envelope is null ? null
            : StrOrNull(envelope, "message") ?? StrOrNull(envelope, "error") ?? StrOrNull(envelope, "detail")
              ?? (envelope["data"] is JsonObject data ? StrOrNull(data, "message") ?? StrOrNull(data, "error") : null)
              ?? (envelope["meta"] is JsonArray meta ? meta.Select(m => m is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) : null);
        return AxisServiceMessages.Refused(message);
    }

    private static string? FindVendorId(JsonNode? node, int depth)
    {
        if (depth > 16)
        {
            return null;
        }

        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, value) in obj)
                {
                    var key = new string([.. name.Where(char.IsAsciiLetterOrDigit)]);
                    if (key.Equals("vendorid", StringComparison.OrdinalIgnoreCase) && value is JsonValue v && Scalar(v) is { } found)
                    {
                        return found;
                    }
                }

                foreach (var (_, value) in obj)
                {
                    if (FindVendorId(value, depth + 1) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            case JsonArray array:
                foreach (var value in array)
                {
                    if (FindVendorId(value, depth + 1) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    private static string? Scalar(JsonValue value)
    {
        if (value.TryGetValue<string>(out var text))
        {
            text = text.Trim();
            return text.Length is > 0 and <= 128 ? text : null;
        }

        return value.TryGetValue<long>(out var number) ? number.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static AxisLoanWithPassword? LoanOf(JsonObject item)
    {
        if (Int(item, "id") is not { } id)
        {
            return null;
        }

        var loanable = item["loanable"] as JsonObject ?? new JsonObject();
        var ports = AxisLoanPorts.Parse(StrOrNull(loanable, "internal_ip"));
        var loan = new AxisLoan(
            id,
            Int(loanable, "id") ?? 0,
            Str(loanable, "model"),
            Str(loanable, "type"),
            ImageUrl(StrOrNull(loanable, "image_url")),
            Str(item, "selected_firmware"),
            (AxisLoanStatus)(Int(item, "status") ?? 0),
            Time(item["loan_start"]) ?? DateTimeOffset.MinValue,
            Time(item["loan_end"]) ?? DateTimeOffset.MinValue,
            AxisServiceUrls.LoanHost,
            ports?.Http ?? 0,
            ports?.Https ?? 0,
            ports?.Rtsp ?? 0,
            ports?.Ssh ?? 0,
            Str(item, "username"));
        return new AxisLoanWithPassword(loan, Str(item, "password"));
    }

    /// <summary>The <c>data</c> of a successful envelope (null when it has none).</summary>
    private static JsonNode? Data(string json) => Envelope(json)["data"];

    private static JsonObject Envelope(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: Options);
        }
        catch (JsonException ex)
        {
            throw new AxisServiceException(AxisServiceMessages.Unreadable, inner: ex);
        }

        if (root is not JsonObject envelope)
        {
            throw Unreadable();
        }

        if (envelope["success"] is not JsonValue success || !success.TryGetValue<bool>(out var ok))
        {
            throw Unreadable();
        }

        return ok ? envelope : throw new AxisServiceException(RefusalOf(envelope));
    }

    private static AxisServiceException Unreadable() => new(AxisServiceMessages.Unreadable);

    /// <summary>An absolute https URL on axis.com for the image path of the Virtual Loan Tool; null for anything else.</summary>
    private static string? ImageUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        if (!Uri.TryCreate(AxisServiceUrls.LoanToolPage, path.Trim(), out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !(uri.Host.Equals("www.axis.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".axis.com", StringComparison.OrdinalIgnoreCase))
            || uri.UserInfo.Length > 0)
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    private static string Str(JsonObject obj, string name) => StrOrNull(obj, name) ?? string.Empty;

    private static string? StrOrNull(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        return value.TryGetValue<long>(out var number) ? number.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static int? Int(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static bool? Bool(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        return value.TryGetValue<int>(out var number) ? number != 0 : null;
    }

    private static DateTimeOffset? Time(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text)
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : null;
}

/// <summary>The host's texts of the Axis services besides <see cref="AxisServiceTexts"/>.</summary>
public static class AxisServiceMessages
{
    /// <summary>The answer could not be read.</summary>
    public const string Unreadable = "Axis answered in a way OADM does not understand.";

    /// <summary>The loan is not in the user's list.</summary>
    public const string LoanNotFound = "This loan is not in your list of loans.";

    /// <summary>The loan's camera cannot be reached yet.</summary>
    public const string LoanNotReady = "The loan is not ready yet.";

    /// <summary>Axis sent something that is not an app.</summary>
    public const string NoApp = "Axis did not send an app.";

    /// <summary>Axis refused, with its own message when it gave one.</summary>
    public static string Refused(string? message) =>
        string.IsNullOrWhiteSpace(message) ? "Axis refused the request." : "Axis refused the request: " + Cut(message.Trim()).TrimEnd('.') + ".";

    /// <summary>The service could not be reached.</summary>
    public static string NotReached(string reason) => "Axis could not be reached: " + reason + ".";

    private static string Cut(string text) => text.Length > 300 ? text[..300] : text;
}
