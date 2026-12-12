using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.AppManagement.DeveloperModeTask;

/// <summary>
/// The camera's owner authentication key (VAPIX <c>oak.cgi</c> <c>getOAK</c>, API <c>oak</c> 1.x, Administrator). The key is
/// held in memory for the one request to Axis and never stored, logged or shown (docs/spec/development-center.md rule 6).
/// </summary>
public static class OakClient
{
    public const string Path = "/axis-cgi/oak.cgi";

    /// <summary>The camera cannot reach axis.com itself (a proxy, no internet).</summary>
    public const int NoInternetCode = 1100;

    public const string NoInternet = "The camera cannot reach axis.com. Developer Mode needs direct internet access. Nothing was changed.";

    public const string NoKey = "The camera did not give its owner authentication key. Nothing was changed.";

    /// <summary>The request body.</summary>
    public const string Body = """{"apiVersion":"1.0","method":"getOAK"}""";

    /// <summary>Asks the camera for its key; throws <see cref="InvalidOperationException"/> with the text for the user.</summary>
    public static async Task<string> GetOakAsync(IVapixClient vapix, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vapix);
        using var request = new HttpRequestMessage(HttpMethod.Post, Path)
        {
            Content = new StringContent(Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        using var response = await vapix.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException($"The camera answered {(int)response.StatusCode} to the key request. Nothing was changed.");
        }

        return Parse(text);
    }

    /// <summary>The key of a <c>getOAK</c> answer; throws <see cref="InvalidOperationException"/> for an error (1100: no internet).</summary>
    public static string Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
                if (code == NoInternetCode)
                {
                    throw new InvalidOperationException(NoInternet);
                }

                var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                    ? $"The camera refused the key request (error {code}). Nothing was changed."
                    : $"The camera refused the key request: {message.Trim()} (error {code}). Nothing was changed.");
            }

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("oak", out var oak) && oak.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(oak.GetString()))
            {
                return oak.GetString()!.Trim();
            }
        }
        catch (JsonException)
        {
            // falls through: no key
        }

        throw new InvalidOperationException(NoKey);
    }
}
