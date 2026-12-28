using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.Provisioning.Engine;
using Oadm.Plugins.Provisioning.Model;
using Oadm.Plugins.Provisioning.Nodes;
using Oadm.Plugins.Schedules.Engine;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;
using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.Schedules.Tests.Server;

/// <summary>A test's own folder, removed afterwards.</summary>
internal sealed class TempRoot : IDisposable
{
    public TempRoot()
    {
        Root = Path.Combine(Path.GetTempPath(), "oadm-snapshot-tests", Guid.NewGuid().ToString("N"));
        Data = Path.Combine(Root, "plugin-data", SchedulesInfo.PluginId);
        Pictures = Path.Combine(Root, "pictures");
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Pictures);
    }

    public string Root { get; }

    public string Data { get; }

    public string Pictures { get; }

    public string[] Names() => [.. Directory.EnumerateFileSystemEntries(Pictures).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}

/// <summary>Save snapshots on one camera (docs/spec/schedules.md "Save snapshots").</summary>
public sealed class SnapshotsNodeTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private readonly TempRoot _temp = new();
    private readonly DeviceTable _devices = new();
    private readonly PictureCamera _camera = new();
    private readonly NodeVault _vault = new(new FakeSettings(), null, null, null, new FakeTimeProvider(EngineHarness.Start));

    public void Dispose()
    {
        _vault.Dispose();
        _temp.Dispose();
    }

    private async Task<NodeResult> RunAsync(FakeDevice? device = null, string? folder = null)
    {
        device = _devices.Add(device ?? new FakeDevice { Serial = "b8a44f32a078" });
        var host = new RunNodeHost(new GateRunner(_devices), null, _devices, new OneCamera(_camera), _vault, new FakeTimeProvider(EngineHarness.Start), new ProvisioningOptions(), "Schedule Nightly");
        var action = EngineHarness.Action("s1", NodeKind.Snapshots, new SnapshotsSettings(folder ?? _temp.Pictures));
        var run = new NodeRun(host, new CameraInfo(device.Serial, device.Address, device.Model, device.Id), new Profile { Nodes = [action] }, action);
        return await new SnapshotsNode().RunAsync(run, CancellationToken.None);
    }

    private static HttpResponseMessage Picture(byte[]? bytes = null) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes ?? Jpeg) };

    private static VideoSource Source(int camera, int sensor, params VideoResolution[] resolutions) => new(camera, "Camera " + camera, sensor, resolutions);

    [Fact]
    public async Task One_sensor_gives_one_picture_in_the_highest_resolution_as_the_camera_sends_it()
    {
        _camera.Sources = [Source(1, 0, new VideoResolution(640, 360), new VideoResolution(1920, 1080)), Source(2, 0, new VideoResolution(640, 360))];
        _camera.Respond = (_, _) => Picture();

        Assert.Equal(NodeResult.Success("Saved 1 picture."), await RunAsync());
        Assert.Equal(["B8A44F32A078_1.jpg"], _temp.Names());
        Assert.Equal(Jpeg, await File.ReadAllBytesAsync(Path.Combine(_temp.Pictures, "B8A44F32A078_1.jpg")));
        Assert.Equal(["GET axis-cgi/jpg/image.cgi?camera=1&resolution=1920x1080"], _camera.Requests);
    }

    [Fact]
    public async Task Every_sensor_gives_its_first_view_area()
    {
        _camera.Sources = [Source(1, 0), Source(2, 1), Source(3, 0), Source(4, 1)];
        _camera.Respond = (_, _) => Picture();

        Assert.Equal(NodeResult.Success("Saved 2 pictures."), await RunAsync());
        Assert.Equal(["B8A44F32A078_1.jpg", "B8A44F32A078_2.jpg"], _temp.Names());
        Assert.Equal(["GET axis-cgi/jpg/image.cgi?camera=1", "GET axis-cgi/jpg/image.cgi?camera=2"], _camera.Requests);
    }

    [Fact]
    public async Task A_camera_that_lists_no_sources_gives_view_area_1()
    {
        _camera.Sources = null;
        _camera.Respond = (_, _) => Picture();

        Assert.Equal(NodeResult.Success("Saved 1 picture."), await RunAsync());
        Assert.Equal(["B8A44F32A078_1.jpg"], _temp.Names());
    }

    [Fact]
    public async Task A_device_without_video_is_not_needed_and_not_asked()
    {
        var result = await RunAsync(new FakeDevice { Category = DeviceCategory.Speaker });

        Assert.Equal(NodeResult.NotNeeded("The device has no video."), result);
        Assert.Empty(_camera.Requests);
    }

    [Fact]
    public async Task One_sensor_without_a_picture_is_a_warning_that_names_it()
    {
        _camera.Sources = [Source(1, 0), Source(2, 1)];
        _camera.Respond = (request, _) => request.RequestUri!.OriginalString.Contains("camera=2", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Error: no video") }
            : Picture();

        Assert.Equal(NodeResult.Warning("Saved 1 picture. Sensor 2: The device did not send a JPEG picture."), await RunAsync());
        Assert.Equal(["B8A44F32A078_1.jpg"], _temp.Names());
    }

    [Fact]
    public async Task Every_sensor_failing_is_an_error_and_leaves_no_half_picture()
    {
        _camera.Sources = [Source(1, 0), Source(2, 1)];
        _camera.Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Error") };

        var result = await RunAsync();

        Assert.Equal(NodeState.Error, result.State);
        Assert.Equal("Sensor 1: The device did not send a JPEG picture. Sensor 2: The device did not send a JPEG picture.", result.Message);
        Assert.Empty(_temp.Names());
    }

    [Fact]
    public async Task A_picture_larger_than_32_MB_is_refused_by_its_length_and_while_it_is_read()
    {
        _camera.Respond = (_, _) => Picture(new byte[SnapshotsNode.MaxPictureBytes + 1]);
        var declared = await RunAsync();
        Assert.Equal("Sensor 1: The picture is larger than 32 MB.", declared.Message);

        _camera.Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new UnknownLength(SnapshotsNode.MaxPictureBytes + 1)) };
        var streamed = await RunAsync(new FakeDevice { Serial = "B8A44F32A079" });
        Assert.Equal("Sensor 1: The picture is larger than 32 MB.", streamed.Message);
        Assert.Empty(_temp.Names());
    }

    [Fact]
    public async Task A_folder_that_is_gone_or_refuses_the_file_is_an_error()
    {
        _camera.Respond = (_, _) => Picture();
        var gone = await RunAsync(folder: Path.Combine(_temp.Root, "gone"));
        Assert.Equal(NodeResult.Error("The folder cannot be written: This folder does not exist on the server."), gone);
        Assert.Empty(_camera.Requests);

        // A folder under the picture's name: nothing can be put there.
        Directory.CreateDirectory(Path.Combine(_temp.Pictures, "B8A44F32A078_1.jpg"));
        var refused = await RunAsync();
        Assert.Equal(NodeState.Error, refused.State);
        Assert.StartsWith("The folder cannot be written: ", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["B8A44F32A078_1.jpg"], _temp.Names()); // no temporary file stays
    }

    [Fact]
    public async Task A_serial_that_is_not_12_hex_characters_never_becomes_a_file_name()
    {
        _camera.Respond = (_, _) => Picture();

        Assert.Equal(NodeState.Error, (await RunAsync(new FakeDevice { Serial = "..\\..\\evil" })).State);
        Assert.Empty(_camera.Requests);
        Assert.Null(SnapshotsNode.FileName("B8A44F32A078X", 0));
        Assert.Equal("B8A44F32A078_4.jpg", SnapshotsNode.FileName("b8a44f32a078", 3));
    }

    [Fact]
    public void Deleting_takes_only_the_names_OADM_gives()
    {
        string[] all =
        [
            "B8A44F32A078_1.jpg", "accc8e000001_12.jpg", "B8A44F32A078_1.jpg.bak", "B8A44F32A078_1.jpeg", "B8A44F32A07_1.jpg",
            "B8A44F32A078_x.jpg", "notes.txt", "holiday.jpg",
        ];
        foreach (var name in all)
        {
            File.WriteAllText(Path.Combine(_temp.Pictures, name), "x");
        }

        SnapshotsNode.DeletePictures(_temp.Pictures, CancellationToken.None);

        Assert.Equal(all.Skip(2).Order(StringComparer.Ordinal), _temp.Names());
    }

    [Fact]
    public void A_folder_is_required_and_a_full_path()
    {
        var node = new SnapshotsNode();
        Assert.Equal(ServerFolderTexts.ChooseFolder, node.Check(null, ProfileCheckContext.Empty));
        Assert.Equal(ServerFolderTexts.ChooseFolder, node.Check(NodeSettings.Write(new SnapshotsSettings("  ")), ProfileCheckContext.Empty));
        Assert.Equal("Choose a folder on the server.", node.Check(NodeSettings.Write(new SnapshotsSettings("pictures")), ProfileCheckContext.Empty));
        Assert.Null(node.Check(NodeSettings.Write(new SnapshotsSettings(_temp.Pictures)), ProfileCheckContext.Empty));
        Assert.Equal(("Save snapshots", "Save the snapshots"), (node.Name, node.StepName));
    }

    private sealed class PictureCamera : FakeCamera, IVapixClient
    {
        /// <summary>What GetVideoSourcesAsync lists; null: a host that cannot list them.</summary>
        public IReadOnlyList<VideoSource>? Sources { get; set; } = [new VideoSource(1, "Camera", 0, [])];

        public Task<IReadOnlyList<VideoSource>> GetVideoSourcesAsync(CancellationToken ct) =>
            Sources is null ? Task.FromException<IReadOnlyList<VideoSource>>(new NotSupportedException()) : Task.FromResult(Sources);
    }

    private sealed class OneCamera(IVapixClient camera) : IVapixClientFactory
    {
        public Task<IVapixClient> CreateAsync(Guid deviceId, CancellationToken ct) => Task.FromResult(camera);
    }

    /// <summary>A JPEG start and zeros, of a length nobody knows beforehand.</summary>
    private sealed class UnknownLength(int length) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(count, length - _position);
            Array.Clear(buffer, offset, read);
            if (_position == 0 && read >= 2)
            {
                buffer[offset] = 0xFF;
                buffer[offset + 1] = 0xD8;
            }

            _position += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Who may save Save snapshots, which folders are refused, and what a run deletes.</summary>
public sealed class SnapshotsScheduleTests : IAsyncLifetime
{
    private readonly TempRoot _temp = new();
    private readonly FakeTimeProvider _time = new(EngineHarness.Start);
    private readonly FakeUserCalls _users = new();
    private readonly FakeServerFolderCheck _folders = new();
    private FakeCoreContext _ctx = null!;
    private SchedulesPlugin _plugin = null!;

    public async Task InitializeAsync()
    {
        _time.SetLocalTimeZone(TimeZoneInfo.Utc);
        _ctx = new FakeCoreContext { EventPublisher = new FakeEventPublisher(), DataDirectory = _temp.Data, FolderCheck = _folders, UserCalls = _users };
        _ctx.Add(new FakeDevice());
        _plugin = new SchedulesPlugin(new SchedulesOptions(), _time);
        await _plugin.StartAsync(_ctx, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _plugin.DisposeAsync();
        _temp.Dispose();
    }

    private static Schedule NewSchedule(string name, params string?[] folders) => new()
    {
        Name = name,
        Devices = new ScheduleDevices { Kind = ScheduleDevicesKind.All },
        When = new ScheduleWhen { Recurrence = Recurrence.Daily, Time = new TimeOnly(23, 0) },
        Actions = [.. folders.Select((f, i) => EngineHarness.Action("s" + i, NodeKind.Snapshots, new SnapshotsSettings(f)))],
    };

    private FakeCallContext Admin()
    {
        var call = _ctx.CallAsAllDevices("anna");
        call.IsAdministrator = true;
        return call;
    }

    private async Task<T> CallAsync<T>(ICallContext call, string method, object payload) =>
        PluginJson.Parse<T>(await _ctx.InvokeAsync(_plugin, call, method, JsonSerializer.Serialize(payload, SchedulesJson.Options)), SchedulesJson.Options);

    private Task<ScheduleReply> SaveAsync(ICallContext call, Schedule schedule) => CallAsync<ScheduleReply>(call, SchedulesMethods.Save, new ScheduleRequest(schedule));

    private async Task<string> FolderErrorAsync(ICallContext call, string? folder) =>
        (await CallAsync<ScheduleCheck>(call, SchedulesMethods.Check, new ScheduleRequest(NewSchedule("Other", folder)))).ActionErrors.GetValueOrDefault("s0") ?? string.Empty;

    [Fact]
    public async Task Only_an_administrator_saves_it()
    {
        var operatorCall = _ctx.CallAsAllDevices("olaf");
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => SaveAsync(operatorCall, NewSchedule("Pictures", _temp.Pictures)));
        Assert.Equal("Save snapshots: Only an administrator can save snapshots to a folder.", refused.Message);
        Assert.Empty(_folders.Checked); // nothing is read or written on the disk for them

        var saved = await SaveAsync(Admin(), NewSchedule("Pictures", _temp.Pictures));
        Assert.True(saved.Check.IsValid);
    }

    [Fact]
    public async Task Every_refusal_of_the_folder_stands_at_the_action()
    {
        var admin = Admin();
        Assert.Equal(ServerFolderTexts.ChooseFolder, await FolderErrorAsync(admin, null));
        Assert.Equal("Choose a folder on the server.", await FolderErrorAsync(admin, "pictures"));
        Assert.StartsWith("This folder does not exist.", await FolderErrorAsync(admin, Path.Combine(_temp.Root, "gone")), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_temp.Root, "gone"))); // never created
        Assert.StartsWith("Choose a folder outside the plugins' data", await FolderErrorAsync(admin, _temp.Data), StringComparison.Ordinal);

        _folders.Refuse(_temp.Pictures, ServerFolderTexts.SystemFolder);
        Assert.Equal(ServerFolderTexts.SystemFolder, await FolderErrorAsync(admin, _temp.Pictures));
    }

    [Fact]
    public async Task The_check_writes_a_probe_and_removes_it()
    {
        Assert.Equal(string.Empty, await FolderErrorAsync(Admin(), _temp.Pictures));
        Assert.Empty(_temp.Names());
    }

    [Fact]
    public async Task A_folder_belongs_to_one_action_of_one_schedule()
    {
        var admin = Admin();
        var saved = await SaveAsync(admin, NewSchedule("Pictures", _temp.Pictures));

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => SaveAsync(admin, NewSchedule("Second", _temp.Pictures + Path.DirectorySeparatorChar)));
        Assert.Equal("Save snapshots: Another schedule saves to this folder.", refused.Message);

        var again = await SaveAsync(admin, saved.Schedule with { Name = "Pictures at night" });
        Assert.True(again.Check.IsValid);

        var other = Directory.CreateDirectory(Path.Combine(_temp.Root, "other")).FullName;
        var twice = await CallAsync<ScheduleCheck>(admin, SchedulesMethods.Check, new ScheduleRequest(NewSchedule("Twice", other, other)));
        Assert.Equal((false, "Another schedule saves to this folder."), (twice.ActionErrors.ContainsKey("s0"), twice.ActionErrors["s1"]));
    }

    [Fact]
    public async Task A_run_deletes_the_pictures_of_the_run_before_and_needs_an_administrator_as_owner()
    {
        await using var h = new EngineHarness();
        h.AddDevices(1);
        var old = Path.Combine(_temp.Pictures, "B8A44F32A078_1.jpg");
        var notes = Path.Combine(_temp.Pictures, "notes.txt");
        await File.WriteAllTextAsync(old, "x");
        await File.WriteAllTextAsync(notes, "x");
        var stored = await h.AddAsync(s => s with { Actions = [EngineHarness.Action("s1", NodeKind.Snapshots, new SnapshotsSettings(_temp.Pictures))] });

        await h.Engine.RunNowAsync(stored.Schedule.Id, "anna", CancellationToken.None);
        var refused = await h.EndedAsync(stored.Schedule.Id);
        Assert.Equal((RunResult.Failed, "Only an administrator can save snapshots to a folder."), (refused.Result, refused.Reason));
        Assert.True(File.Exists(old));

        var admin = FakeCallContext.Over(h.Devices, tasks: h.OwnerTasks, userName: "anna");
        admin.IsAdministrator = true;
        h.Owner(new TestCall(admin));
        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.Engine.RunNowAsync(stored.Schedule.Id, "anna", CancellationToken.None);
        await Eventually.TrueAsync(() => h.Runs(stored.Schedule.Id) is { Count: 2 } runs && runs.All(r => r.Result != RunResult.Running) && !h.Engine.IsRunning(stored.Schedule.Id), "the second run ended");

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(notes));
    }
}
