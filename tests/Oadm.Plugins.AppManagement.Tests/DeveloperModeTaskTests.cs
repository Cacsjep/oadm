using System.Net;
using System.Web;

using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.Acap;
using Oadm.Plugins.Acap.Tests;
using Oadm.Plugins.AppManagement.DeveloperModeTask;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;
using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.AppManagement.Tests;

/// <summary>
/// Turn on Developer Mode (docs/spec/development-center.md "Developer Mode"): the four named steps with a fake camera and a
/// fake Axis; every refusal before the install leaves the camera untouched.
/// </summary>
public sealed class DeveloperModeTaskTests
{
    private const string Serial = "B8A44F631339";
    private const string Oak = "OAK-1234-5678";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
    private readonly DeveloperModeCamera _camera = new();
    private readonly FakeAxisDeveloperMode _axis = new() { ExpectedOak = Oak };
    private readonly DeveloperModeTaskPlugin _plugin;

    public DeveloperModeTaskTests()
    {
        _plugin = new DeveloperModeTaskPlugin(_time, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));
        _axis.Apps[Serial] = new AxisDeveloperModeApp("developermode_1_0_0_aarch64_signed.eap",
            EapBuilder.FromManifest(EapBuilder.Manifest("developermode", "1.0.0", friendlyName: "Developer Mode", vendor: "Axis Communications")));
    }

    private static FakeDevice Device(string firmware = "13.1.8", params DeviceApi[] apis) => new()
    {
        Serial = Serial,
        FirmwareVersion = firmware,
        Apis = apis.Length > 0 ? apis : [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.3")],
    };

    private FakeTaskContext Context() => new(_camera) { AxisDeveloperMode = _axis };

    private async Task<FakeTaskContext> RunAsync(FakeTaskContext? context = null, IDeviceInfo? device = null)
    {
        var ctx = context ?? Context();
        await StepRun.RunAsync(ctx.Steps, () => _plugin.ExecuteAsync(ctx, device ?? Device(), "{}", CancellationToken.None));
        return ctx;
    }

    private async Task<(FakeTaskContext Context, Exception Error)> FailAsync(FakeTaskContext? context = null)
    {
        var ctx = context ?? Context();
        var error = await Assert.ThrowsAnyAsync<Exception>(() => StepRun.RunAsync(ctx.Steps, () => _plugin.ExecuteAsync(ctx, Device(), "{}", CancellationToken.None)));
        return (ctx, error);
    }

    /// <summary>The check waits for the app on the fake clock: moves it on until the task ends (started, or given up).</summary>
    private async Task DriveClockAsync(Task task) =>
        await Eventually.TrueAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(2));
            return task.IsCompleted;
        }, "the check ended");

    [Fact]
    public void It_is_a_task_in_the_Applications_group_without_a_dialog()
    {
        Assert.Equal("oadm.developer-mode", _plugin.Id);
        Assert.Equal("Turn on Developer Mode", _plugin.DisplayName);
        Assert.Equal(TaskGroups.Applications, _plugin.Group);
        Assert.False(_plugin.RequiresDialog);
        Assert.Equal(["run"], _plugin.Permissions.Select(p => p.Key));
    }

    [Theory]
    [InlineData("13.1.8", true, true, true)]
    [InlineData("12.6.97", true, true, false)]
    [InlineData("13.1.8", false, true, false)]
    [InlineData("13.1.8", true, false, false)]
    public void CanRun_needs_AXIS_OS_13_and_both_APIs(string firmware, bool oak, bool application, bool expected)
    {
        List<DeviceApi> apis = [new("param-cgi", "1.0")];
        if (oak)
        {
            apis.Add(new("oak", "1.0"));
        }

        if (application)
        {
            apis.Add(new("application", "1.3"));
        }

        var device = Device(firmware, [.. apis]);
        Assert.Equal(expected, _plugin.CanRun(device));
        if (!expected)
        {
            Assert.False(string.IsNullOrWhiteSpace(_plugin.NotSupportedReason(device)));
        }
    }

    [Fact]
    public void A_different_major_version_of_the_key_API_does_not_fit()
    {
        Assert.False(_plugin.CanRun(Device("13.1.8", new DeviceApi("oak", "2.0"), new DeviceApi("application", "1.3"))));
    }

    [Fact]
    public async Task The_four_steps_install_the_app_and_log_the_vendor_id()
    {
        var ctx = await RunAsync();

        Assert.Equal(
        [
            "Read the owner authentication key: Done",
            "Get the Developer Mode app from Axis: Done",
            "Install the Developer Mode app: Done",
            "Check that Developer Mode is on: Done",
            "Completed: Done",
        ], StepRun.Lines(ctx.Steps));
        Assert.Equal([Serial], _axis.Requests);
        Assert.Equal(["upload"], _camera.Changes);
        Assert.Contains(ctx.LogLines, l => l.EndsWith("Vendor ID for your apps: 4b", StringComparison.Ordinal));
        Assert.DoesNotContain(ctx.LogLines, l => l.Contains(Oak, StringComparison.Ordinal));
        Assert.DoesNotContain(Oak, string.Join('\n', StepRun.Lines(ctx.Steps).Concat(ctx.Steps.Snapshot().Select(s => s.Detail ?? ""))), StringComparison.Ordinal);
        Assert.Equal("POST /axis-cgi/apidiscovery.cgi", _camera.Requests[0]); // the fresh API check comes first
    }

    [Fact]
    public async Task An_app_that_does_not_start_by_itself_is_started()
    {
        _camera.StartsAfterInstall = false;
        var ctx = Context();

        var task = StepRun.RunAsync(ctx.Steps, () => _plugin.ExecuteAsync(ctx, Device(), "{}", CancellationToken.None));
        await DriveClockAsync(task);

        await task;
        Assert.Equal(["upload", "start developermode"], _camera.Changes);
    }

    [Fact]
    public async Task An_app_that_never_runs_fails_the_check()
    {
        _camera.StartsAfterInstall = false;
        _camera.StartWorks = false;
        var ctx = Context();
        var task = StepRun.RunAsync(ctx.Steps, () => _plugin.ExecuteAsync(ctx, Device(), "{}", CancellationToken.None));
        await DriveClockAsync(task);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => task);
        Assert.Equal(DeveloperModeTaskPlugin.NotRunning, error.Message);
        Assert.Equal(TaskStepState.Failed, ctx.Steps.Snapshot().Single(s => s.Name == DeveloperModeTaskPlugin.StepCheck).State);
    }

    [Fact]
    public async Task No_internet_on_the_camera_fails_the_first_step_and_changes_nothing()
    {
        _camera.OakAnswer = """{"apiVersion":"1.0","method":"getOAK","error":{"code":1100,"message":"Internal error"}}""";

        var (ctx, error) = await FailAsync();

        Assert.Equal("The camera cannot reach axis.com. Developer Mode needs direct internet access. Nothing was changed.", error.Message);
        Assert.Equal("Read the owner authentication key: Failed", StepRun.Lines(ctx.Steps)[0]);
        Assert.Empty(_axis.Requests);
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task A_camera_below_AXIS_OS_13_is_refused_before_the_key_is_read()
    {
        _camera.Info = _camera.Info with { Version = "12.6.97" };

        var (_, error) = await FailAsync();

        Assert.IsType<DeviceNotCompatibleException>(error);
        Assert.DoesNotContain(_camera.Requests, r => r.Contains("oak.cgi", StringComparison.Ordinal));
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task A_missing_API_in_the_fresh_list_is_refused()
    {
        _camera.Apis = [new DeviceApi("application", "1.3")];

        var (_, error) = await FailAsync();

        Assert.IsType<DeviceNotCompatibleException>(error);
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task Without_a_sign_in_nothing_is_asked()
    {
        _axis.HasSession = false;

        var (_, error) = await FailAsync();

        Assert.Equal(DeveloperMode.SignIn, error.Message);
        Assert.DoesNotContain(_camera.Requests, r => r.Contains("oak.cgi", StringComparison.Ordinal));
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task An_older_host_without_Developer_Mode_changes_nothing()
    {
        var (_, error) = await FailAsync(new FakeTaskContext(_camera));

        Assert.EndsWith("Nothing was changed.", error.Message, StringComparison.Ordinal);
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task Axis_refusing_the_key_fails_the_second_step_with_its_message_and_installs_nothing()
    {
        _axis.Refusal = "The serial number is not registered.";

        var (ctx, error) = await FailAsync();

        Assert.Equal("The serial number is not registered. Nothing was changed.", error.Message);
        Assert.Equal(TaskStepState.Failed, ctx.Steps.Snapshot().Single(s => s.Name == DeveloperModeTaskPlugin.StepGetApp).State);
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task An_expired_sign_in_says_so_and_installs_nothing()
    {
        _axis.Expire();

        var (_, error) = await FailAsync();

        Assert.Equal(AxisServiceTexts.Expired, error.Message);
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task An_app_for_another_architecture_is_refused_before_the_upload()
    {
        _axis.Apps[Serial] = new AxisDeveloperModeApp("developermode_armv7hf.eap",
            EapBuilder.FromManifest(EapBuilder.Manifest("developermode", "1.0.0", architecture: "armv7hf")));

        var (ctx, error) = await FailAsync();

        Assert.EndsWith("Nothing was changed.", error.Message, StringComparison.Ordinal);
        Assert.Equal(TaskStepState.Failed, ctx.Steps.Snapshot().Single(s => s.Name == DeveloperModeTaskPlugin.StepInstall).State);
        Assert.Empty(_camera.Changes);
    }

    [Fact]
    public async Task A_broken_package_is_refused_before_the_upload()
    {
        _axis.Apps[Serial] = new AxisDeveloperModeApp("developermode.eap", [1, 2, 3]);

        var (_, error) = await FailAsync();

        Assert.EndsWith("Nothing was changed.", error.Message, StringComparison.Ordinal);
        Assert.Empty(_camera.Changes);
    }

    [Theory]
    [InlineData("""{"apiVersion":"1.0","method":"getOAK","data":{"oak":"ABC"}}""", "ABC", null)]
    [InlineData("""{"apiVersion":"1.0","method":"getOAK","error":{"code":1100,"message":"x"}}""", null, OakClient.NoInternet)]
    public void The_key_answer_is_parsed(string json, string? oak, string? error)
    {
        if (error is null)
        {
            Assert.Equal(oak, OakClient.Parse(json));
        }
        else
        {
            Assert.Equal(error, Assert.ThrowsAny<Exception>(() => OakClient.Parse(json)).Message);
        }
    }
}

/// <summary>A camera on AXIS OS 13 with the key API and the Application API; upload.cgi installs the app (running or not).</summary>
internal sealed class DeveloperModeCamera : FakeCamera
{
    private readonly List<InstalledApplication> _apps = [];

    public DeveloperModeCamera()
    {
        Apis = [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.3")];
        Info = new BasicDeviceInfo("B8A44F631339", "M3138-LVE", "AXIS M3138-LVE", "AXIS M3138-LVE Dome Camera", "13.1.8", "Axis Artpec-8", "aarch64", "Dome Camera");
        Respond = Answer;
    }

    public string OakAnswer { get; set; } = """{"apiVersion":"1.0","method":"getOAK","data":{"oak":"OAK-1234-5678"}}""";

    /// <summary>The camera starts the app after the install by itself.</summary>
    public bool StartsAfterInstall { get; set; } = true;

    /// <summary>control.cgi start starts it.</summary>
    public bool StartWorks { get; set; } = true;

    public List<string> Changes { get; } = [];

    public int ListCalls { get; private set; }

    private HttpResponseMessage? Answer(HttpRequestMessage request, string? body)
    {
        var uri = request.RequestUri!;
        var text = uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString;
        var path = text.Split('?')[0];
        var query = HttpUtility.ParseQueryString(text.Contains('?', StringComparison.Ordinal) ? text.Split('?', 2)[1] : string.Empty);
        switch (path)
        {
            case OakClient.Path:
                return Text(OakAnswer);
            case ApplicationApiClient.ListPath:
                ListCalls++;
                return Text(Samples.ListXml([.. _apps]));
            case ApplicationApiClient.ConfigPath:
                return Text("<reply result=\"ok\">\n\t<param name=\"AllowUnsigned\" value=\"false\"/>\n</reply>");
            case ApplicationApiClient.UploadPath:
                Changes.Add("upload");
                _apps.Add(Samples.App("developermode", "Developer Mode", "1.0.0", StartsAfterInstall ? "Running" : "Stopped", vendor: "Axis Communications"));
                return Text("OK");
            case ApplicationApiClient.ControlPath:
                Changes.Add($"{query["action"]} {query["package"]}");
                if (StartWorks)
                {
                    var app = _apps.Single(a => a.Name == query["package"]);
                    _apps[_apps.IndexOf(app)] = app with { Status = "Running" };
                }

                return Text("OK");
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
}
