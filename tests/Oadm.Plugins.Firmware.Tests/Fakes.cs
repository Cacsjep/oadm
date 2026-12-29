using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.Firmware.Tests;

internal static class Fixture
{
    public static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    public static readonly DeviceApi Fwmgr110 = new("fwmgr", "1.10", "Firmware Management", "official");

    public static IReadOnlyList<DeviceApi> RecordedApis()
    {
        using var doc = JsonDocument.Parse(Read("apidiscovery-subset-p3265v.json"));
        return [.. doc.RootElement.GetProperty("data").GetProperty("apiList").EnumerateArray()
            .Select(a => new DeviceApi(a.GetProperty("id").GetString()!, a.GetProperty("version").GetString()!, a.GetProperty("name").GetString(), a.GetProperty("status").GetString()))];
    }

    /// <summary>Synthetic image with deterministic content (the content is never inspected).</summary>
    public static byte[] Image(int size = 2 * 1024 * 1024, byte seed = 7)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        data[0] = 0xA5;
        data[1] = 0x5A;
        return data;
    }
}

internal sealed class FakeDevice(DeviceStatus status = DeviceStatus.Ok, string model = "P3265-V", string version = "11.11.160", params DeviceApi[] apis) : IDeviceInfo
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Serial => "B8A44F631339";
    public string Address { get; init; } = "10.0.0.48";
    public string? HostName => null;
    public string? Model { get; } = model;
    public string? FirmwareVersion { get; } = version;
    public DeviceStatus Status { get; } = status;
    public DeviceCategory Category => DeviceCategory.Camera;
    public bool HasVideo => true;
    public IReadOnlyList<DeviceApi> Apis { get; } = apis.Length == 0 ? [Fixture.Fwmgr110] : apis;
}

internal sealed class FakeFiles : IUploadedFiles
{
    private readonly Dictionary<string, (UploadedFile File, byte[] Data)> _files = [];

    public int Opens { get; private set; }

    public UploadedFile Add(string name, byte[] data)
    {
        var file = new UploadedFile(Guid.NewGuid().ToString("N"), name, data.Length, Convert.ToHexString(SHA256.HashData(data)));
        _files[file.Id] = (file, data);
        return file;
    }

    public Task<UploadedFile?> FindAsync(string fileId, CancellationToken ct) =>
        Task.FromResult(_files.TryGetValue(fileId, out var f) ? f.File : null);

    public Task<Stream> OpenReadAsync(string fileId, CancellationToken ct)
    {
        Opens++;
        return Task.FromResult<Stream>(new MemoryStream(_files[fileId].Data, writable: false));
    }
}

internal sealed class RecordingContext : ITaskExecutionContext
{
    public RecordingContext(IVapixClient vapix, IUploadedFiles files)
    {
        Vapix = vapix;
        Files = files;
        Steps = new TaskStepList(onWarning: ReportWarning);
    }

    /// <summary>The task's steps, with the server's semantics (see <c>StepRun</c>).</summary>
    public TaskStepList Steps { get; }

    public List<(int Percent, string? Message)> Reports { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<(TaskLogLevel Level, string Message)> Logs { get; } = [];
    public Guid TaskId { get; } = Guid.NewGuid();
    public IVapixClient Vapix { get; }
    public ILogger Logger => NullLogger.Instance;
    public ICorePlugin? Owner => null;
    public IUploadedFiles Files { get; }

    /// <summary>The MyAxis downloads of the user who started the task; null: the host offers none.</summary>
    public IAxisDownloads? AxisDownloads { get; set; }

    public Task<AnonymousDeviceAnswer?> ReadAnonymousAsync(CancellationToken ct) => Task.FromResult((Vapix as FakeAxisDevice)?.Anonymous());

    public void ReportProgress(int percent, string? message = null) => Reports.Add((percent, message));

    public void PlanSteps(params string[] names) => Steps.Plan(names);

    public ITaskStep BeginStep(string name) => Steps.Begin(name);

    public void ReportWarning(string message) => Warnings.Add(message);

    public void Log(TaskLogLevel level, string message) => Logs.Add((level, message));
}

internal sealed class QueryContext(IVapixClient vapix) : ITaskQueryContext
{
    public IVapixClient Vapix { get; } = vapix;
    public ILogger Logger => NullLogger.Instance;
}

/// <summary>What the fake device does after it accepted an upgrade.</summary>
internal enum AfterUpgrade
{
    /// <summary>Goes down for <see cref="FakeAxisDevice.DownProbes"/> probes, then answers with the new version.</summary>
    Restart,

    /// <summary>Goes down and comes back with the old version (the new image did not start).</summary>
    RollBack,

    /// <summary>Goes down and never answers again.</summary>
    NeverBack,

    /// <summary>Never goes down.</summary>
    NeverDown,
}

/// <summary>
/// Simulated Axis device behind <see cref="IVapixClient"/>: apidiscovery, basicdeviceinfo (also the
/// anonymous variant) and firmwaremanagement.cgi status / upgrade (multipart) / commit.
/// </summary>
internal sealed class FakeAxisDevice : IVapixClient
{
    public string ProdNbr { get; set; } = "P3265-V";
    public string Version { get; set; } = "11.11.160";
    public string NewVersion { get; set; } = "12.11.77";
    public IReadOnlyList<DeviceApi> Apis { get; set; } = Fixture.RecordedApis();
    public string StatusJson { get; set; } = Fixture.Read("fwmgr-status-p3265v-12.11.77.json");
    public int? UpgradeErrorCode { get; set; }

    /// <summary>The list.cgi reply; null answers 404 (no application API).</summary>
    public string? ApplicationsXml { get; set; }
    public bool DropConnectionAfterUpload { get; set; }
    public int CommitFailures { get; set; }

    /// <summary>Commits refused with AXIS OS 12's "not finished booting" answer before the device accepts one.</summary>
    public int CommitsWhileBooting { get; set; }
    public AfterUpgrade After { get; set; } = AfterUpgrade.Restart;
    public int DownProbes { get; set; } = 3;

    /// <summary>The reset made a new certificate: the connection that trusts the old one fails after the restart.</summary>
    public bool NewCertificate { get; set; }

    /// <summary>
    /// Probes that get lost right after the upgrade while the device still installs (a timeout, a site link): it then
    /// answers <see cref="InstallingProbes"/> times with the old version before <see cref="After"/> applies.
    /// </summary>
    public int LostProbes { get; set; }
    public int InstallingProbes { get; set; } = 2;

    /// <summary>The device refuses the status request once the image is in (the stored credentials no longer work).</summary>
    public bool StatusFailsAfterUpgrade { get; set; }

    public List<string> Methods { get; } = [];
    public string? UpgradeJson { get; private set; }
    public string? UploadedFileName { get; private set; }
    public byte[]? UploadedBytes { get; private set; }
    public string? UpgradeContentType { get; private set; }
    public int Commits { get; private set; }
    public int Probes { get; private set; }
    public bool Committed { get; private set; } = true;

    private bool _upgraded;
    private bool _restarted;
    private int _downCount;
    private int _lostCount;
    private int _installingCount;

    public Uri BaseAddress { get; } = new("https://10.0.0.48/");

    public Task<BasicDeviceInfo> GetBasicDeviceInfoAsync(CancellationToken ct)
    {
        Methods.Add("getAllProperties");
        return Task.FromResult(new BasicDeviceInfo("B8A44F631339", ProdNbr, "AXIS " + ProdNbr, null, Version, "931.11", "aarch64", "Dome Camera"));
    }

    public Task<IReadOnlyDictionary<string, string>> ListParametersAsync(IEnumerable<string> groups, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task RestartAsync(CancellationToken ct) => throw new NotSupportedException("restart must not be used");

    public Task<IReadOnlyList<DeviceApi>> GetApiListAsync(CancellationToken ct)
    {
        Methods.Add("getApiList");
        return Task.FromResult(Apis);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = request.RequestUri!.OriginalString;
        if (path.EndsWith("basicdeviceinfo.cgi", StringComparison.Ordinal))
        {
            Methods.Add("getAllUnrestrictedProperties");
            return Probe();
        }

        if (path == "axis-cgi/applications/list.cgi")
        {
            Methods.Add("list.cgi");
            return ApplicationsXml is { } xml
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }

        Assert.Equal("axis-cgi/firmwaremanagement.cgi", path);
        Assert.Equal(HttpMethod.Post, request.Method);
        var contentType = request.Content!.Headers.ContentType!.MediaType;
        if (contentType == "multipart/form-data")
        {
            return await UpgradeAsync(request, ct);
        }

        var json = await request.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var method = doc.RootElement.GetProperty("method").GetString()!;
        Methods.Add(method);
        return method switch
        {
            "status" => Status(),
            "commit" => Commit(),
            _ => Json($$"""{"apiVersion":"1.10","method":"{{method}}","error":{"code":405,"message":"Unknown method in request."} }"""),
        };
    }

    private HttpResponseMessage Commit()
    {
        Commits++;
        if (CommitsWhileBooting > 0)
        {
            CommitsWhileBooting--;
            return Json("""{"apiVersion":"1.10","method":"commit","error":{"code":500,"message":"The system hasn't finished booting yet."}}""");
        }

        if (CommitFailures > 0)
        {
            CommitFailures--;
            return Json("""{"apiVersion":"1.10","method":"commit","error":{"code":500,"message":"Internal error"}}""");
        }

        Committed = true;
        return Json($$"""{"apiVersion":"1.10","method":"commit","data":{"firmwareVersion":"{{Version}}"} }""");
    }

    private HttpResponseMessage Status()
    {
        if (Committed)
        {
            return Json(StatusJson);
        }

        if (StatusFailsAfterUpgrade)
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        // The new image runs only after the restart (an image of the version the device already runs: the same version before and after).
        if (_restarted)
        {
            return Json(UncommittedStatus());
        }

        // The old version runs: after a rollback the new image is the inactive one, while the device installs there is none.
        var inactive = After == AfterUpgrade.RollBack && _downCount >= DownProbes ? $$""","inactiveFirmwareVersion":"{{NewVersion}}" """ : string.Empty;
        return Json($$"""{"apiVersion":"1.10","method":"status","data":{"activeFirmwareVersion":"{{Version}}"{{inactive}},"isCommited":true} }""");
    }

    private string UncommittedStatus() =>
        $$"""{"apiVersion":"1.10","method":"status","data":{"activeFirmwareVersion":"{{Version}}","inactiveFirmwareVersion":"11.11.160","isCommited":false,"timeToRollback":1700} }""";

    private async Task<HttpResponseMessage> UpgradeAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Methods.Add("upgrade");
        UpgradeContentType = request.Content!.Headers.ContentType!.ToString();
        var parts = await Multipart.ParseAsync(request.Content, ct);
        Assert.Equal(2, parts.Count);
        Assert.Equal("json", parts[0].Name);
        Assert.Equal("file", parts[1].Name);
        UpgradeJson = Encoding.UTF8.GetString(parts[0].Body);
        UploadedFileName = parts[1].FileName;
        UploadedBytes = parts[1].Body;
        if (UpgradeErrorCode is { } code)
        {
            return Json($$"""{"apiVersion":"1.10","context":"oadm","method":"upgrade","error":{"code":{{code}},"message":"Upgrade failed."} }""");
        }

        _upgraded = true;
        using var doc = JsonDocument.Parse(UpgradeJson);
        Committed = doc.RootElement.GetProperty("params").GetProperty("autoCommit").GetString() != "never";
        if (DropConnectionAfterUpload)
        {
            throw new HttpRequestException("The response ended prematurely.");
        }

        return Json($$"""{"apiVersion":"1.10","context":"oadm","method":"upgrade","data":{"firmwareVersion":"{{NewVersion}}"} }""");
    }

    private HttpResponseMessage Probe()
    {
        Probes++;
        if (!_upgraded)
        {
            return Unrestricted(Version);
        }

        if (_lostCount < LostProbes)
        {
            _lostCount++;
            throw new HttpRequestException("The request timed out");
        }

        if (LostProbes > 0 && _installingCount < InstallingProbes)
        {
            _installingCount++;
            return Unrestricted(Version);
        }

        if (After == AfterUpgrade.NeverDown)
        {
            return Unrestricted(Version);
        }

        if (_downCount < DownProbes || After == AfterUpgrade.NeverBack)
        {
            _downCount++;
            throw new HttpRequestException("No route to host");
        }

        if (After == AfterUpgrade.Restart)
        {
            Version = NewVersion;
            _restarted = true;
            if (NewCertificate)
            {
                throw new HttpRequestException("The certificate changed");
            }
        }

        return Unrestricted(Version);
    }

    /// <summary>What the host reads without a login and with any certificate.</summary>
    public AnonymousDeviceAnswer? Anonymous() => _restarted ? new AnonymousDeviceAnswer(Version, NewCertificate) : null;

    private HttpResponseMessage Unrestricted(string version) =>
        Json($$"""{"apiVersion":"1.3","data":{"propertyList":{"ProdNbr":"{{ProdNbr}}","Version":"{{version}}","SerialNumber":"B8A44F631339"} } }""");

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

/// <summary>
/// A clock that stands still until someone waits on it: every timer moves it forward by its due time and fires at
/// once (on the thread pool). Timeouts measured with it count waits, not real time.
/// </summary>
internal sealed class SteppingClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(Interlocked.Read(ref _ticks));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            Interlocked.Add(ref _ticks, dueTime.Ticks);
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new NoTimer();
    }

    private sealed class NoTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>Minimal multipart/form-data parser for assertions (reads the serialized request body).</summary>
internal static class Multipart
{
    public sealed record Part(string? Name, string? FileName, string? ContentType, byte[] Body, string RawHeaders);

    public static async Task<List<Part>> ParseAsync(HttpContent content, CancellationToken ct)
    {
        var contentType = content.Headers.ContentType!;
        var boundary = contentType.Parameters.Single(p => p.Name == "boundary").Value!.Trim('"');
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        return Parse(ms.ToArray(), boundary);
    }

    public static List<Part> Parse(byte[] body, string boundary)
    {
        var delimiter = Encoding.ASCII.GetBytes("--" + boundary);
        var parts = new List<Part>();
        var pos = IndexOf(body, delimiter, 0);
        Assert.True(pos >= 0, "boundary not found");
        while (true)
        {
            pos += delimiter.Length;
            if (body.AsSpan(pos).StartsWith("--"u8))
            {
                break;
            }

            pos += 2; // CRLF
            var headerEnd = IndexOf(body, "\r\n\r\n"u8.ToArray(), pos);
            var headers = Encoding.ASCII.GetString(body, pos, headerEnd - pos);
            var bodyStart = headerEnd + 4;
            var next = IndexOf(body, delimiter, bodyStart);
            var bodyEnd = next - 2; // CRLF before the delimiter
            parts.Add(new Part(Header(headers, "name"), Header(headers, "filename"), ContentType(headers), body[bodyStart..bodyEnd], headers));
            pos = next;
        }

        return parts;
    }

    private static string? Header(string headers, string param)
    {
        foreach (var line in headers.Split("\r\n"))
        {
            if (!line.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var piece in line.Split(';').Select(p => p.Trim()))
            {
                if (piece.StartsWith(param + "=", StringComparison.Ordinal))
                {
                    return piece[(param.Length + 1)..].Trim('"');
                }
            }
        }

        return null;
    }

    private static string? ContentType(string headers) =>
        headers.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))?["Content-Type:".Length..].Trim();

    private static int IndexOf(byte[] haystack, byte[] needle, int start)
    {
        var i = haystack.AsSpan(start).IndexOf(needle);
        return i < 0 ? -1 : start + i;
    }
}
