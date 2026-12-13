using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.AppManagement.Loans;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Tasks;
using Oadm.Sdk.Testing;
using Oadm.Sdk.Vapix;

namespace Oadm.Plugins.AppManagement.Tests;

/// <summary>
/// The loan watch (docs/spec/development-center.md "Loan cameras in OADM") with a fake clock: a ready loan's camera is
/// added once with the tag, Developer Mode starts for AXIS OS 13 once the camera is Ok, an ended loan's camera leaves,
/// a hand-added camera is never touched, an expired sign-in stops the reads but not the removal by end time.
/// </summary>
public sealed class LoanWatchTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeCoreContext _ctx;
    private readonly FakeUserCalls _users = new();
    private readonly FakePluginAudit _audit = new();
    private readonly FakeDeviceAutoAdd _autoAdd;
    private readonly FakeAxisLoans _loans;
    private readonly FakeCallContext _anna;
    private readonly LoanWatch _watch;

    public LoanWatchTests()
    {
        _ctx = new FakeCoreContext { UserCalls = _users, Audit = _audit };
        _autoAdd = new FakeDeviceAutoAdd(_ctx);
        _ctx.AutoAdd = _autoAdd;
        _loans = new FakeAxisLoans(_ctx, _time);
        _anna = _ctx.CallAsAllDevices("anna");
        _anna.AxisLoans = _loans;
        _users.Set("anna", _anna);
        _watch = new LoanWatch(_ctx, _time);
    }

    public async ValueTask DisposeAsync() => await _watch.DisposeAsync();

    private AxisLoan Loan(int id, string axisOs = "12.6.97", AxisLoanStatus status = AxisLoanStatus.Active, TimeSpan? length = null) =>
        _loans.Add(_loans.Loan(id, "M3138-LVE", axisOs, status, Now, Now + (length ?? TimeSpan.FromHours(2))));

    /// <summary>A page read the list: the watch applies it at its next look (never inside the page's call).</summary>
    private async Task RememberAsync()
    {
        await _watch.RememberAsync(_anna, [.. _loans.Loans.Values], CancellationToken.None);
        await _watch.TickAsync(CancellationToken.None);
    }

    private async Task AdvanceAsync(TimeSpan by)
    {
        _time.Advance(by);
        await _watch.TickAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Reading_the_same_list_again_reports_no_change()
    {
        var changes = 0;
        _watch.Changed += _ => Interlocked.Increment(ref changes);
        Loan(1060);

        await RememberAsync();
        await RememberAsync();

        // A page reads the list after each change: a change for every read would make it read without end.
        Assert.Equal(1, Volatile.Read(ref changes));
    }

    [Fact]
    public async Task A_ready_loan_is_added_once_with_its_tag_and_audited()
    {
        Loan(1060);
        await RememberAsync();

        var device = Assert.Single(_ctx.DeviceList);
        Assert.Equal("195.60.68.14:41060", device.Address);
        Assert.Equal([LoanInfo.Tag], device.Tags);
        Assert.Equal(device.Id, _watch.Find("anna", 1060)!.DeviceId);
        Assert.True(_watch.Find("anna", 1060)!.Owned);
        Assert.Equal([LoanTexts.Added("AXIS M3138-LVE", "anna")], _audit.Entries);

        await AdvanceAsync(LoanInfo.WatchInterval);
        Assert.Single(_ctx.DeviceList);
        Assert.Single(_loans.Calls, c => c == "add 1060");
    }

    [Fact]
    public async Task Ready_and_added_loans_are_read_from_Axis_only_every_10_minutes()
    {
        Loan(1060);
        await RememberAsync();
        var reads = _loans.Calls.Count(c => c == "loans");

        await AdvanceAsync(LoanInfo.WatchInterval);
        await AdvanceAsync(LoanInfo.WatchIdleInterval - LoanInfo.WatchInterval - TimeSpan.FromSeconds(1));
        Assert.Equal(reads, _loans.Calls.Count(c => c == "loans")); // nothing waits: no call to Axis

        await AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(reads + 1, _loans.Calls.Count(c => c == "loans"));
    }

    [Fact]
    public async Task A_scheduled_loan_is_added_when_it_becomes_ready()
    {
        Loan(1061, status: AxisLoanStatus.Scheduled);
        await RememberAsync();
        Assert.Empty(_ctx.DeviceList);

        _loans.SetStatus(1061, AxisLoanStatus.UpgradingOs);
        await AdvanceAsync(LoanInfo.WatchInterval);
        Assert.Empty(_ctx.DeviceList);

        _loans.SetStatus(1061, AxisLoanStatus.Active);
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(_ctx.DeviceList); // the next read is a minute after the last

        await AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Single(_ctx.DeviceList);
    }

    [Fact]
    public async Task The_camera_leaves_at_the_end_time_without_a_read()
    {
        Loan(1062, length: TimeSpan.FromMinutes(90));
        await RememberAsync();
        var id = Assert.Single(_ctx.DeviceList).Id;
        _loans.Failure = new HttpRequestException("offline"); // Axis cannot be reached: the end time still counts

        await AdvanceAsync(TimeSpan.FromMinutes(90));

        Assert.Empty(_ctx.DeviceList);
        Assert.Equal([id], _autoAdd.Removed);
        Assert.Contains(LoanTexts.Removed("AXIS M3138-LVE", "anna"), _audit.Entries);
        Assert.Empty(_watch.Users); // no loans left: the user is no longer watched
        Assert.False(_ctx.PluginSettings.Values.ContainsKey(LoanInfo.WatchSettingsKey));
    }

    [Theory]
    [InlineData(AxisLoanStatus.Expired)]
    [InlineData(AxisLoanStatus.Cancelled)]
    public async Task An_ended_loan_removes_its_camera(AxisLoanStatus status)
    {
        Loan(1063);
        await RememberAsync();

        _loans.SetStatus(1063, status);
        await AdvanceAsync(LoanInfo.WatchIdleInterval); // ready and added: the next read after 10 min

        Assert.Empty(_ctx.DeviceList);
        Assert.Single(_autoAdd.Removed);
    }

    [Fact]
    public async Task A_loan_gone_from_the_list_removes_its_camera()
    {
        Loan(1064);
        await RememberAsync();

        _loans.Forget(1064);
        await AdvanceAsync(LoanInfo.WatchIdleInterval); // ready and added: the next read after 10 min

        Assert.Empty(_ctx.DeviceList);
    }

    [Fact]
    public async Task Return_removes_the_camera_at_once()
    {
        Loan(1065);
        await RememberAsync();

        await _watch.ReturnedAsync("anna", 1065, CancellationToken.None);

        Assert.Empty(_ctx.DeviceList);
    }

    [Fact]
    public async Task A_loan_returned_before_the_watch_took_it_in_never_comes_back()
    {
        Loan(1090);
        await _watch.RememberAsync(_anna, [.. _loans.Loans.Values], CancellationToken.None); // queued for the next look
        await _loans.ReturnAsync(1090, CancellationToken.None);

        await _watch.ReturnedAsync("anna", 1090, CancellationToken.None);
        await _watch.TickAsync(CancellationToken.None);

        Assert.DoesNotContain(_watch.KeptList("anna")!.Value.Loans, l => l.Id == 1090); // My loans no longer shows it
        Assert.Empty(_ctx.DeviceList);
        Assert.DoesNotContain(_loans.Calls, c => c == "add 1090");
    }

    [Fact]
    public async Task A_loan_Axis_no_longer_knows_never_stops_the_others()
    {
        _loans.AddOutcome = loan => loan.Id == 1091
            ? throw new AxisServiceException("This loan is not in your list of loans.")
            : new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, _ctx.Add(new FakeDevice { Address = "195.60.68.14:41092" }, new FakeCamera()).Id, "Added.");
        Loan(1091);
        Loan(1092);

        await RememberAsync();

        Assert.Null(_watch.Find("anna", 1091)!.DeviceId); // tried again at the next read
        Assert.NotNull(_watch.Find("anna", 1092)!.DeviceId);
    }

    [Fact]
    public async Task A_camera_added_by_hand_is_never_removed()
    {
        var own = _ctx.Add(new FakeDevice { Address = "195.60.68.14:41066" }, new FakeCamera());
        Loan(1066);
        await RememberAsync();

        Assert.Equal(own.Id, _watch.Find("anna", 1066)!.DeviceId);
        Assert.False(_watch.Find("anna", 1066)!.Owned);

        _loans.SetStatus(1066, AxisLoanStatus.Expired);
        await AdvanceAsync(LoanInfo.WatchIdleInterval); // ready and added: the next read after 10 min

        Assert.Equal([own.Id], _ctx.DeviceList.Select(d => d.Id));
        Assert.Empty(_autoAdd.Removed);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task An_expired_sign_in_stops_the_reads_but_the_end_time_still_removes()
    {
        Loan(1067, length: TimeSpan.FromHours(1));
        await RememberAsync();
        Assert.Single(_ctx.DeviceList);

        _loans.Expire();
        await AdvanceAsync(LoanInfo.WatchIdleInterval);
        Assert.True(_watch.Users.Single().Stopped);
        var reads = _loans.Calls.Count(c => c == "loans");

        await AdvanceAsync(TimeSpan.FromMinutes(50));
        Assert.Equal(reads, _loans.Calls.Count(c => c == "loans")); // stopped: no more reads
        Assert.Empty(_ctx.DeviceList); // the hour is over: removed anyway
    }

    [Fact]
    public async Task A_user_whose_account_is_gone_is_stopped()
    {
        Loan(1068);
        await RememberAsync();
        _users.Remove("anna");

        await AdvanceAsync(LoanInfo.WatchIdleInterval); // ready and added: the next read after 10 min

        Assert.True(_watch.Users.Single().Stopped);
        Assert.Single(_ctx.DeviceList);
    }

    [Fact]
    public async Task Developer_Mode_starts_for_AXIS_OS_13_once_the_camera_is_ok_as_the_loans_user()
    {
        FakeDevice? added = null;
        _loans.AddOutcome = loan =>
        {
            added = _ctx.Add(new FakeDevice { Address = "195.60.68.14:41069", FirmwareVersion = loan.AxisOs, Status = DeviceStatus.Unknown, Tags = [LoanInfo.Tag] }, new FakeCamera());
            return new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, added.Id, "Added.");
        };
        Loan(1069, axisOs: "13.1.8");
        await RememberAsync();
        Assert.Equal(DeveloperModeState.TurningOn, _watch.Find("anna", 1069)!.DeveloperMode);
        Assert.Empty(_ctx.TaskRuns); // not Ok yet

        // The first refresh: Ok with the key and application APIs.
        _ctx.DeviceList[_ctx.DeviceList.IndexOf(added!)] = new FakeDevice
        {
            Id = added!.Id, Address = added.Address, FirmwareVersion = "13.1.8", Status = DeviceStatus.Ok,
            Apis = [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.3")],
        };
        await AdvanceAsync(LoanInfo.WatchInterval);

        var run = Assert.Single(_ctx.TaskRuns);
        Assert.Equal(DeveloperMode.TaskPluginId, run.PluginId);
        Assert.Equal([added.Id], run.DeviceIds);
        Assert.Equal("anna", run.Owner);

        _ctx.EndTask(run.TaskIds[0], TaskEndState.Done);
        await AdvanceAsync(LoanInfo.WatchInterval);
        Assert.Equal(DeveloperModeState.On, _watch.Find("anna", 1069)!.DeveloperMode);

        await AdvanceAsync(LoanInfo.WatchInterval);
        Assert.Single(_ctx.TaskRuns); // never a second run
    }

    private FakeDevice AddOk(string address, bool withApis) => _ctx.Add(new FakeDevice
    {
        Address = address, FirmwareVersion = "13.0.122", Status = DeviceStatus.Ok, Tags = [LoanInfo.Tag],
        Apis = withApis ? [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.0")] : [],
    }, new FakeCamera());

    [Fact]
    public async Task An_Ok_camera_whose_API_list_was_not_read_yet_waits_as_Turning_on()
    {
        FakeDevice? added = null;
        _loans.AddOutcome = _ =>
        {
            added = AddOk("195.60.68.14:41105", withApis: false); // the add marks it Ok before the first full refresh
            return new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, added.Id, "Added.");
        };
        Loan(1105, axisOs: "13.0.122");
        await RememberAsync();
        Assert.Equal(DeveloperModeState.TurningOn, _watch.Find("anna", 1105)!.DeveloperMode); // never Not available
        Assert.Empty(_ctx.TaskRuns);

        _ctx.DeviceList[_ctx.DeviceList.IndexOf(added!)] = new FakeDevice
        {
            Id = added!.Id, Address = added.Address, FirmwareVersion = "13.0.122", Status = DeviceStatus.Ok,
            Apis = [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.0")],
        };
        await AdvanceAsync(LoanInfo.WatchInterval);
        Assert.Equal(DeveloperMode.TaskPluginId, Assert.Single(_ctx.TaskRuns).PluginId);
    }

    [Fact]
    public async Task A_loan_stored_as_Not_available_on_AXIS_OS_13_is_looked_at_again()
    {
        var device = AddOk("195.60.68.14:41106", withApis: true);
        var stored = new WatchState
        {
            Users =
            [
                new WatchedUser
                {
                    UserName = "anna", LastRead = Now,
                    Loans = [new WatchedLoan
                    {
                        LoanId = 1106, Model = "AXIS P1475-LE", AxisOs = "13.0.122", Status = AxisLoanStatus.Active, Start = Now,
                        End = Now + TimeSpan.FromHours(2), DeviceId = device.Id, Owned = true, DeveloperMode = DeveloperModeState.NotAvailable,
                    }],
                },
            ],
        };
        await _ctx.PluginSettings.SetAsync(LoanInfo.WatchSettingsKey, AppManagementJson.Serialize(stored), CancellationToken.None);
        await using var watch = new LoanWatch(_ctx, _time);
        await watch.LoadAsync(CancellationToken.None);

        await watch.TickAsync(CancellationToken.None);

        Assert.Equal([device.Id], Assert.Single(_ctx.TaskRuns).DeviceIds);
        Assert.Equal(DeveloperModeState.TurningOn, watch.Find("anna", 1106)!.DeveloperMode);
    }

    [Fact]
    public async Task A_loan_made_with_the_switch_off_is_Off_and_gets_no_task()
    {
        _loans.AddOutcome = _ =>
        {
            var device = AddOk("195.60.68.14:41107", withApis: true);
            return new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, device.Id, "Added.");
        };
        Loan(1107, axisOs: "13.1.8");
        _watch.WithoutDeveloperMode("anna", [1107]);
        await RememberAsync();
        await AdvanceAsync(LoanInfo.WatchInterval);

        Assert.Single(_ctx.DeviceList); // still added to OADM
        Assert.Equal(DeveloperModeState.Off, _watch.Find("anna", 1107)!.DeveloperMode);
        Assert.Empty(_ctx.TaskRuns);
    }

    [Fact]
    public async Task A_failed_Developer_Mode_task_shows_its_reason()
    {
        _loans.AddOutcome = _ =>
        {
            var device = _ctx.Add(new FakeDevice
            {
                Address = "195.60.68.14:41070", FirmwareVersion = "13.1.8",
                Apis = [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.3")],
            }, new FakeCamera());
            return new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, device.Id, "Added.");
        };
        Loan(1070, axisOs: "13.1.8");
        await RememberAsync();
        var run = Assert.Single(_ctx.TaskRuns);

        _ctx.EndTask(run.TaskIds[0], TaskEndState.Failed, "The camera cannot reach axis.com.");
        await AdvanceAsync(TimeSpan.FromSeconds(10));

        var loan = _watch.Find("anna", 1070)!;
        Assert.Equal(DeveloperModeState.Failed, loan.DeveloperMode);
        Assert.Equal("The camera cannot reach axis.com.", loan.DeveloperModeMessage);
    }

    [Fact]
    public async Task Below_AXIS_OS_13_Developer_Mode_is_not_available_and_no_task_starts()
    {
        Loan(1071, axisOs: "12.6.97");
        await RememberAsync();

        Assert.Equal(DeveloperModeState.NotAvailable, _watch.Find("anna", 1071)!.DeveloperMode);
        Assert.Empty(_ctx.TaskRuns);
    }

    [Fact]
    public async Task Without_the_task_permission_Developer_Mode_fails_with_the_refusal()
    {
        _anna.Permissions = new HashSet<string>(StringComparer.Ordinal) { PermissionKeys.Of(AppManagementInfo.PluginId, LoanInfo.LoanPermission) };
        _loans.AddOutcome = _ =>
        {
            var device = _ctx.Add(new FakeDevice
            {
                Address = "195.60.68.14:41072", FirmwareVersion = "13.1.8",
                Apis = [new DeviceApi("oak", "1.0"), new DeviceApi("application", "1.3")],
            }, new FakeCamera());
            return new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, device.Id, "Added.");
        };
        Loan(1072, axisOs: "13.1.8");
        await RememberAsync();

        Assert.Equal(DeveloperModeState.Failed, _watch.Find("anna", 1072)!.DeveloperMode);
        Assert.Empty(_ctx.TaskRuns);
    }

    [Fact]
    public async Task The_watch_survives_a_restart_from_its_settings()
    {
        Loan(1073, length: TimeSpan.FromHours(1));
        await RememberAsync();
        var deviceId = Assert.Single(_ctx.DeviceList).Id;
        await _watch.DisposeAsync();

        await using var next = new LoanWatch(_ctx, _time);
        await next.LoadAsync(CancellationToken.None);
        Assert.Equal(deviceId, next.Find("anna", 1073)!.DeviceId);

        _time.Advance(TimeSpan.FromHours(1));
        await next.TickAsync(CancellationToken.None);
        Assert.Empty(_ctx.DeviceList);
    }

    [Fact]
    public async Task A_user_with_only_ended_loans_is_not_remembered()
    {
        _loans.Add(_loans.Loan(1074, "M3138-LVE", "12.6.97", AxisLoanStatus.Expired, Now - TimeSpan.FromHours(3), Now - TimeSpan.FromHours(1)));
        await RememberAsync();

        Assert.Empty(_watch.Users);
        Assert.Empty(_ctx.DeviceList);
    }

    [Fact]
    public async Task The_loop_reads_every_minute_on_the_fake_clock_while_a_loan_waits()
    {
        Loan(1075, status: AxisLoanStatus.Scheduled, length: TimeSpan.FromHours(5));
        await RememberAsync();
        var reads = _loans.Calls.Count(c => c == "loans");
        _watch.Start();

        _time.Advance(LoanInfo.WatchInterval);
        await Eventually.TrueAsync(() => _loans.Calls.Count(c => c == "loans") > reads, "the loop read the loans");
    }
}
