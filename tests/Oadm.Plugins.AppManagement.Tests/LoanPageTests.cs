using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.AppManagement.Client;
using Oadm.Sdk.Client.Controls;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;

namespace Oadm.Plugins.AppManagement.Tests;

/// <summary>
/// The page Development Center (docs/spec/development-center.md): its tabs by permission, the Virtual Loan tab's filters, the
/// Loan dialog's checks and refusals per product, My loans' row actions, Developer Mode on the Applications tab.
/// </summary>
public sealed class LoanPageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    private static readonly string LoanKey = PermissionKeys.Of(AppManagementInfo.PluginId, LoanInfo.LoanPermission);
    private static readonly string ViewKey = PermissionKeys.Of(AppManagementInfo.PluginId, AppManagementInfo.ViewPermission);

    private readonly FakeTimeProvider _time = new(Now);

    internal static IReadOnlyList<AxisLoanProduct> Products() =>
    [
        new(12, "M3138-LVE", "Dome camera", null, "12.6.97", ["11.11.150", "12.6.97", "13.1.8"], "ARTPEC-8", "aarch64", "3840x2160", true, false, 2023, true, null),
        new(13, "Q1656-LE", "Box camera", null, "13.1.8", ["13.1.8"], "ARTPEC-8", "aarch64", "3840x2160", true, true, 2024, false, Now + TimeSpan.FromHours(15)),
        new(14, "P3265-LVE", "Dome camera", null, "11.11.150", ["11.11.150"], "ARTPEC-7", "armv7hf", "1920x1080", false, true, 2021, true, null),
        new(15, "C1410", "Network speaker", null, "12.6.97", ["12.6.97"], "ARTPEC-7", "armv7hf", null, false, null, 2022, true, null),
    ];

    internal static IReadOnlyList<LoanRow> Loans() =>
    [
        new() { Id = 1060, ProductId = 12, Model = "M3138-LVE", Type = "Dome camera", AxisOs = "13.1.8", Status = AxisLoanStatus.Active, Start = Now - TimeSpan.FromMinutes(40), End = Now + TimeSpan.FromMinutes(80), Address = "195.60.68.14:41060", UserName = "vlt-user", DeviceId = Guid.NewGuid(), DeveloperMode = DeveloperModeState.On },
        new() { Id = 1061, ProductId = 13, Model = "Q1656-LE", Type = "Box camera", AxisOs = "13.1.8", Status = AxisLoanStatus.UpgradingOs, Start = Now, End = Now + TimeSpan.FromDays(3), Address = "195.60.68.14:41061", UserName = "vlt-user", DeveloperMode = DeveloperModeState.Failed, DeveloperModeMessage = "The camera cannot reach axis.com." },
        new() { Id = 1062, ProductId = 14, Model = "P3265-LVE", Type = "Dome camera", AxisOs = "11.11.150", Status = AxisLoanStatus.Scheduled, Start = Now + TimeSpan.FromHours(5), End = Now + TimeSpan.FromHours(7), Address = "195.60.68.14:41062", UserName = "vlt-user", DeveloperMode = DeveloperModeState.NotAvailable },
    ];

    private static FakePageContext Context()
    {
        var ctx = new FakePageContext().WithEmptyServer();
        ctx.Answers[AppManagementMethods.LoanProducts] = _ => AppManagementJson.Serialize(new LoanProductsReply { Products = Products() });
        ctx.Answers[AppManagementMethods.Loans] = _ => AppManagementJson.Serialize(new LoansReply { Loans = Loans() });
        return ctx;
    }

    [Fact]
    public void The_page_has_three_tabs_and_the_loan_tabs_need_Loan_devices()
    {
        var ctx = Context();
        using var page = new DevelopmentCenterViewModel(ctx, _time);
        Assert.Equal(["Applications", "Virtual Loan", "My loans"], page.Tabs.Select(t => t.Title));
        Assert.True(page.IsApplicationsTab);
        Assert.Equal("Development Center", new DevelopmentCenterPage().Title);

        ctx.Denied.Add(LoanKey);
        ctx.RaisePermissionsChanged();
        Assert.Equal(["Applications"], page.Tabs.Select(t => t.Title));

        ctx.Denied.Remove(LoanKey);
        ctx.Denied.Add(ViewKey);
        ctx.RaisePermissionsChanged();
        Assert.Equal(["Virtual Loan", "My loans"], page.Tabs.Select(t => t.Title));
        Assert.True(page.IsVirtualLoanTab);
    }

    [Fact]
    public async Task The_Virtual_Loan_tab_reads_once_when_shown_and_again_on_Refresh()
    {
        var ctx = Context();
        using var page = new DevelopmentCenterViewModel(ctx, _time);
        page.Show(page.VirtualLoanTab);
        Assert.Equal(0, ctx.CallsOf(AppManagementMethods.LoanProducts)); // the page is not shown yet: nothing goes to Axis

        page.Activate();
        await page.VirtualLoan.Loading;
        page.Show(page.ApplicationsTab);
        page.Show(page.VirtualLoanTab);
        Assert.Equal(1, ctx.CallsOf(AppManagementMethods.LoanProducts));
        Assert.Equal(4, page.VirtualLoan.Products.Count);

        await page.VirtualLoan.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, ctx.CallsOf(AppManagementMethods.LoanProducts));
        Assert.Contains("\"refresh\":true", ctx.LastPayloadOf(AppManagementMethods.LoanProducts), StringComparison.Ordinal);
    }

    [Fact]
    public void Search_filters_and_Only_available_narrow_the_grid()
    {
        var vm = new VirtualLoanViewModel(Context(), _time);
        vm.Apply(new LoanProductsReply { Products = Products() });
        Assert.Equal(["AXIS C1410", "AXIS M3138-LVE", "AXIS P3265-LVE", "AXIS Q1656-LE"], vm.Products.Select(p => p.Model));
        Assert.Equal("Available in 15 h", vm.All.Single(p => p.Id == 13).Availability);
        Assert.Equal(Oadm.Sdk.Devices.DeviceKind.Speaker, KindOf(vm, 15));
        Assert.Equal(Oadm.Sdk.Devices.DeviceKind.DomeCamera, KindOf(vm, 12));

        vm.OnlyAvailable = true;
        Assert.DoesNotContain(vm.Products, p => p.Id == 13);

        vm.SearchText = "lve";
        Assert.Equal([12, 14], vm.Products.Select(p => p.Id));

        vm.SearchText = string.Empty;
        vm.OnlyAvailable = false;
        Tick(vm.ArchitectureChoices, "armv7hf");
        Assert.Equal([15, 14], vm.Products.Select(p => p.Id).OrderDescending());
        Assert.True(vm.Filters.Kinds.Single(k => k.Name == "Architecture").IsSet);

        Tick(vm.AudioInChoices, LoanProductRow.Yes);
        Assert.Equal([14], vm.Products.Select(p => p.Id));

        vm.Filters.ClearCommand.Execute(null);
        Assert.Equal(4, vm.Products.Count);

        Tick(vm.AxisOsChoices, "AXIS OS 13");
        Assert.Equal([13], vm.Products.Select(p => p.Id));
        Tick(vm.YearChoices, "2021");
        Assert.Empty(vm.Products);
        Assert.Equal(VirtualLoanViewModel.NothingMatches, vm.EmptyText);
    }

    [Theory]
    [InlineData("AXIS D2210-VE", "Radar", Oadm.Sdk.Devices.DeviceKind.Radar)] // recorded: vlt_get_loans_radar.json
    [InlineData("AXIS Q6225-LE", "PTZ Camera", Oadm.Sdk.Devices.DeviceKind.PtzCamera)]
    [InlineData("AXIS Q8752-E", "Bispectral Zoom PTZ Camera", Oadm.Sdk.Devices.DeviceKind.ThermalCamera)]
    [InlineData("AXIS P1377-LE", "Network Camera", Oadm.Sdk.Devices.DeviceKind.FixedCamera)]
    [InlineData("AXIS A1601", "Network Door Controller", Oadm.Sdk.Devices.DeviceKind.DoorController)]
    [InlineData("AXIS A9188", "Network I/O Relay Module", Oadm.Sdk.Devices.DeviceKind.IoModule)]
    [InlineData("AXIS I8016-LVE", "Network Intercom", Oadm.Sdk.Devices.DeviceKind.Intercom)]
    public void Loan_rows_show_the_kind_of_device(string model, string type, Oadm.Sdk.Devices.DeviceKind kind)
    {
        var product = new AxisLoanProduct(30, model, type, null, "12.6.97", ["12.6.97"], "ARTPEC-8", "aarch64", null, false, null, 2024, true, null);
        Assert.Equal(kind, new LoanProductRow(product, Now).Kind);
        var loan = new LoanRow { Id = 2000, ProductId = 30, Model = model, Type = type, AxisOs = "12.6.97", Status = AxisLoanStatus.Active, Start = Now, End = Now + TimeSpan.FromHours(2), Address = "195.60.68.14:41070", UserName = "vlt-user" };
        Assert.Equal(kind, new MyLoanRow(loan, Now).Kind);
    }

    private static Oadm.Sdk.Devices.DeviceKind KindOf(VirtualLoanViewModel vm, int id) => vm.All.Single(p => p.Id == id).Kind;

    private static void Tick(CheckChoiceList list, string value) => list.Items.Single(i => Equals(i.Value, value)).Chosen = true;

    [Fact]
    public void Without_a_sign_in_the_tab_says_so()
    {
        var vm = new VirtualLoanViewModel(Context(), _time);
        vm.Apply(new LoanProductsReply { Message = AxisServiceTexts.SignIn, NeedsSignIn = true });

        Assert.Equal("Sign in to MyAxis to loan devices.", vm.Message);
        Assert.False(vm.ShowEmpty);
    }

    [Fact]
    public async Task Loan_opens_the_dialog_for_the_selected_products_and_then_shows_My_loans()
    {
        var ctx = Context();
        using var page = new DevelopmentCenterViewModel(ctx, _time);
        var dialogs = new FakeLoanDialogs { Answer = true };
        page.Dialogs = dialogs;
        page.VirtualLoan.Apply(new LoanProductsReply { Products = Products() });
        Assert.False(page.VirtualLoan.LoanCommand.CanExecute(null));
        Assert.Equal(VirtualLoanViewModel.SelectProducts, page.VirtualLoan.LoanBlockedReason);

        page.VirtualLoan.SetSelection(page.VirtualLoan.Products.Where(p => p.Id is 12 or 13));
        await page.VirtualLoan.LoanCommand.ExecuteAsync(null);

        var dialog = Assert.Single(dialogs.Shown);
        Assert.Equal([12, 13], dialog.Items.Select(i => i.Product.Id).Order());
        Assert.True(page.IsMyLoansTab);
    }

    [Fact]
    public void AXIS_OS_Platform_and_Type_always_show_and_Clear_filters_sets_them_to_all()
    {
        var vm = new VirtualLoanViewModel(Context(), _time);
        vm.Apply(new LoanProductsReply { Products = Products() });
        Assert.Equal(["AXIS OS", "Platform", "Type"], vm.Filters.Shown.Select(k => k.Name));
        Assert.Equal("AXIS OS: All versions", vm.Filters.Shown[0].Text);
        Assert.False(vm.Filters.CanClear); // nothing chosen: nothing to clear

        vm.Filters.Remove(vm.Filters.Shown[0]); // a pinned chip has no x: it stays
        Assert.Equal(3, vm.Filters.Shown.Count);

        Tick(vm.AxisOsChoices, "AXIS OS 13");
        Assert.True(vm.Filters.CanClear);
        vm.Filters.ClearCommand.Execute(null);
        Assert.Equal(["AXIS OS", "Platform", "Type"], vm.Filters.Shown.Select(k => k.Name));
        Assert.False(vm.Filters.Shown[0].IsSet);
        Assert.Equal(4, vm.Products.Count);
    }

    [Fact]
    public void The_AXIS_OS_choices_are_newest_first_by_number()
    {
        var vm = new VirtualLoanViewModel(Context(), _time);
        vm.Apply(new LoanProductsReply
        {
            Products = [.. Products(), new(16, "M1065-L", "Box camera", null, "9.80.3", ["9.80.3"], "ARTPEC-6", "armv7hf", "1920x1080", true, false, 2018, true, null)],
        });

        Assert.Equal(["AXIS OS 13", "AXIS OS 12", "AXIS OS 11", "AXIS OS 9"], vm.AxisOsChoices.Items.Select(i => i.Name));
    }

    [Fact]
    public void The_Developer_Mode_switch_is_on_and_shows_only_for_AXIS_OS_13()
    {
        var dialog = new LoanDialogViewModel(Context(), Products().Where(p => p.Id is 12 or 14).ToList(), _time);
        Assert.True(dialog.OffersDeveloperMode); // 13.1.8 is chosen for the M3138-LVE
        Assert.True(dialog.TurnOnDeveloperMode);
        Assert.True(dialog.Request().DeveloperMode);

        dialog.TurnOnDeveloperMode = false;
        Assert.False(dialog.Request().DeveloperMode);

        foreach (var item in dialog.Items)
        {
            item.AxisOs = item.Versions.First(v => !DeveloperMode.IsAvailableOn(v));
        }

        Assert.False(dialog.OffersDeveloperMode);
    }

    [Fact]
    public void The_dialog_offers_the_newest_AXIS_OS_first_and_checks_every_field_below_it()
    {
        var dialog = new LoanDialogViewModel(Context(), Products().Take(2).ToList(), _time);
        var item = dialog.Items[0];
        Assert.Equal(["13.1.8", "12.6.97", "11.11.150"], item.Versions);
        Assert.Equal("13.1.8", item.AxisOs);
        Assert.True(dialog.IsFormValid); // 2 hours, now, ACAP test
        Assert.Null(dialog.ErrorOf(nameof(LoanDialogViewModel.CountText))); // untouched: no error shown

        dialog.Duration = LoanDialogViewModel.DurationChoices.Single(c => c.Value == LoanDuration.Days);
        Assert.True(dialog.NeedsCount);
        Assert.Equal("Days", dialog.CountLabel);
        Assert.False(dialog.IsFormValid);
        dialog.CountText = "31";
        Assert.Equal(LoanTexts.EnterCount(LoanInfo.MaxDays), dialog.ErrorOf(nameof(LoanDialogViewModel.CountText)));
        dialog.CountText = "3";
        Assert.Null(dialog.ErrorOf(nameof(LoanDialogViewModel.CountText)));

        dialog.StartLater = true;
        Assert.False(dialog.IsFormValid);
        dialog.StartDate = Now.AddDays(-1);
        dialog.StartTime = TimeSpan.FromHours(9);
        Assert.Equal(LoanTexts.StartInPast, dialog.ErrorOf(nameof(LoanDialogViewModel.StartDate)));
        dialog.StartDate = Now.AddDays(1);
        Assert.Null(dialog.ErrorOf(nameof(LoanDialogViewModel.StartDate)));

        dialog.Reason = LoanDialogViewModel.ReasonChoices.Single(c => c.Value == LoanReason.Other);
        Assert.True(dialog.IsOtherReason);
        Assert.False(dialog.IsFormValid);
        Assert.False(dialog.LoanCommand.CanExecute(null));
        Assert.Equal(LoanTexts.EnterReason, dialog.LoanBlockedReason);
        dialog.OtherReason = "Customer demo";
        Assert.True(dialog.IsFormValid);

        var request = dialog.Request();
        Assert.Equal((LoanDuration.Days, 3, LoanReason.Other, "Customer demo"), (request.Duration, request.Count, request.Reason, request.OtherReason));
        Assert.NotNull(request.Start);
    }

    [Fact]
    public async Task A_refused_product_keeps_its_reason_in_its_row_and_Loan_tries_only_it_again()
    {
        var ctx = Context();
        var calls = 0;
        ctx.Answers[AppManagementMethods.LoanCreate] = payload =>
        {
            calls++;
            var request = AppManagementJson.Deserialize<LoanCreateRequest>(payload);
            return AppManagementJson.Serialize(new LoanCreateReply
            {
                Results = [.. request.Items.Select(i => i.ProductId == 13 && calls == 1
                    ? new LoanCreateResult { ProductId = 13, Error = "The device is not available." }
                    : new LoanCreateResult { ProductId = i.ProductId, LoanId = 2000 + i.ProductId })],
            });
        };
        var dialog = new LoanDialogViewModel(ctx, Products().Take(2).ToList(), _time);
        bool? closed = null;
        dialog.CloseRequested += (_, result) => closed = result;
        Assert.False(dialog.HasResults); // no Status column before the first answer

        await dialog.LoanCommand.ExecuteAsync(null);

        Assert.Null(closed);
        Assert.True(dialog.HasResults);
        Assert.Equal(LoanDialogViewModel.Loaned, dialog.Items.Single(i => i.Product.Id == 12).Result);
        var refused = dialog.Items.Single(i => i.Product.Id == 13);
        Assert.Equal("The device is not available.", refused.Result);
        Assert.True(refused.IsError);
        Assert.True(dialog.AnyLoaned);

        await dialog.LoanCommand.ExecuteAsync(null);

        var second = AppManagementJson.Deserialize<LoanCreateRequest>(ctx.LastPayloadOf(AppManagementMethods.LoanCreate));
        Assert.Equal([13], second.Items.Select(i => i.ProductId));
        Assert.True(closed);
    }

    [Fact]
    public async Task My_loans_shows_status_time_left_and_Developer_Mode()
    {
        var vm = new MyLoansViewModel(Context(), _time);
        vm.Shown();
        await vm.Loading;

        var ready = vm.Loans.Single(l => l.Id == 1060);
        Assert.Equal(("Ready", "1 h 20 min left", "On"), (ready.Status, ready.TimeLeft, ready.DeveloperMode));
        var upgrading = vm.Loans.Single(l => l.Id == 1061);
        Assert.Equal(("Upgrading AXIS OS", "Failed: The camera cannot reach axis.com."), (upgrading.Status, upgrading.DeveloperMode));
        Assert.Equal(("Scheduled", "Not available"), (vm.Loans.Single(l => l.Id == 1062).Status, vm.Loans.Single(l => l.Id == 1062).DeveloperMode));
    }

    [Fact]
    public async Task Open_in_OADM_Copy_password_and_Return_with_confirmation()
    {
        var ctx = Context();
        ctx.Answers[AppManagementMethods.LoanPassword] = _ => AppManagementJson.Serialize(new LoanPasswordReply { Password = "secret-1060" });
        ctx.Answers[AppManagementMethods.LoanReturn] = _ => "{}";
        var dialogs = new FakeLoanDialogs();
        var vm = new MyLoansViewModel(ctx, _time) { Dialogs = dialogs };
        vm.Apply(new LoansReply { Loans = Loans() });
        var row = vm.Loans.Single(l => l.Id == 1060);

        Assert.Equal([MyLoansView.OpenInOadm, MyLoansView.CopyPassword, "-", "Return"], MyLoansView.MenuOf(vm, row).Select(a => a.Text));
        Assert.True(MyLoansView.MenuOf(vm, row)[^1].IsDanger);
        Assert.DoesNotContain(MyLoansView.MenuOf(vm, vm.Loans.Single(l => l.Id == 1061)), a => a.Text == MyLoansView.OpenInOadm); // not in OADM yet

        await vm.OpenInOadmCommand.ExecuteAsync(row);
        Assert.Equal([row.Loan.DeviceId!.Value], Assert.Single(ctx.ShownDevices));

        await vm.CopyPasswordCommand.ExecuteAsync(row);
        Assert.Equal(["secret-1060"], dialogs.Copied);
        Assert.Equal(MyLoansViewModel.PasswordCopied, vm.Notice);

        ctx.ConfirmAnswer = false;
        await vm.ReturnCommand.ExecuteAsync(row);
        Assert.Equal(("Return loan", "Return AXIS M3138-LVE? It is removed from OADM.", "Return"), Assert.Single(ctx.Confirmations));
        Assert.Equal(0, ctx.CallsOf(AppManagementMethods.LoanReturn));

        ctx.ConfirmAnswer = true;
        await vm.ReturnCommand.ExecuteAsync(row);
        Assert.Equal(1, ctx.CallsOf(AppManagementMethods.LoanReturn));
        Assert.Contains("1060", ctx.LastPayloadOf(AppManagementMethods.LoanReturn), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_loans_event_reads_the_list_again()
    {
        var ctx = Context();
        var vm = new MyLoansViewModel(ctx, _time);
        vm.Shown();
        await vm.Loading;

        vm.HandleEvent(new PluginEvent(AppManagementMethods.LoansTopic, "{}"));
        await vm.Loading;
        vm.HandleEvent(new PluginEvent(AppManagementMethods.RowsTopic, "{}"));

        Assert.Equal(2, ctx.CallsOf(AppManagementMethods.Loans));
    }

    [Fact]
    public async Task My_loans_reads_every_30_seconds_while_shown_and_only_the_first_read_covers_the_tab()
    {
        var ctx = Context();
        var gate = new TaskCompletionSource();
        var calls = 0;
        ctx.AnswersAsync[AppManagementMethods.Loans] = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await gate.Task; // the first read waits: the overlay shows meanwhile
            }

            return AppManagementJson.Serialize(new LoansReply { Loans = Loans() });
        };
        using var vm = new MyLoansViewModel(ctx, _time);
        Assert.Equal(0, ctx.CallsOf(AppManagementMethods.Loans));

        vm.Shown();
        Assert.True(vm.ShowOverlay);
        gate.SetResult();
        await vm.Loading;
        Assert.False(vm.ShowOverlay);

        _time.Advance(MyLoansViewModel.PollInterval);
        await Eventually.TrueAsync(() => ctx.CallsOf(AppManagementMethods.Loans) == 2, "the background read");
        await vm.Loading;
        Assert.False(vm.ShowOverlay);
        Assert.Equal(3, vm.Loans.Count);
    }

    [Fact]
    public async Task A_loans_event_during_a_read_reads_once_more_after_it()
    {
        var ctx = Context();
        var gate = new TaskCompletionSource();
        var calls = 0;
        ctx.AnswersAsync[AppManagementMethods.Loans] = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await gate.Task;
            }

            return AppManagementJson.Serialize(new LoansReply { Loans = Loans() });
        };
        using var vm = new MyLoansViewModel(ctx, _time);
        vm.Shown();

        vm.HandleEvent(new PluginEvent(AppManagementMethods.LoansTopic, "{}")); // the task ended while the list was read
        gate.SetResult();

        await Eventually.TrueAsync(() => Volatile.Read(ref calls) == 2 && !vm.IsLoading, "the second read");
    }

    [Fact]
    public async Task A_loans_event_while_My_loans_is_hidden_reads_only_when_it_is_shown_again()
    {
        var ctx = Context();
        using var vm = new MyLoansViewModel(ctx, _time);
        vm.Shown();
        await vm.Loading;
        vm.Hidden();

        vm.HandleEvent(new PluginEvent(AppManagementMethods.LoansTopic, "{}"));
        Assert.Equal(1, ctx.CallsOf(AppManagementMethods.Loans));

        vm.Shown();
        await vm.Loading;
        Assert.Equal(2, ctx.CallsOf(AppManagementMethods.Loans));
    }

    [Fact]
    public void A_loan_camera_joins_the_Applications_choice_and_leaves_it_when_the_loan_ends()
    {
        var ctx = Context();
        using var vm = new ApplicationsViewModel(ctx, _time);
        var mine = Guid.NewGuid();
        vm.DeviceChoice.Set(DeviceChoice.Devices([mine]));
        var loan = Guid.NewGuid();

        _ = vm.IncludeLoanDevicesAsync([loan]);
        Assert.Equal([mine, loan], vm.DeviceChoice.Choice.DeviceIds);

        _ = vm.IncludeLoanDevicesAsync([]);
        Assert.Equal([mine], vm.DeviceChoice.Choice.DeviceIds);
    }

    [Fact]
    public void A_choice_of_all_devices_stays_all_devices_with_a_loan_camera()
    {
        var ctx = Context();
        using var vm = new ApplicationsViewModel(ctx, _time);
        vm.DeviceChoice.Set(DeviceChoice.AllDevices);

        _ = vm.IncludeLoanDevicesAsync([Guid.NewGuid()]);

        Assert.Equal(DeviceChoiceKind.All, vm.DeviceChoice.Choice.Kind);
    }

    [Fact]
    public void An_installed_Developer_Mode_app_that_does_not_run_is_On()
    {
        Assert.Equal(DeveloperModeState.On, DeveloperMode.StateOf("13.1.8", [Samples.App("developermode", "Developer Mode", "1.0.1", "Stopped")]));
        Assert.Equal(DeveloperModeState.Off, DeveloperMode.StateOf("13.1.8", []));
        Assert.Equal(DeveloperModeState.NotAvailable, DeveloperMode.StateOf("12.6.97", []));
    }

    [Fact]
    public void The_Applications_tab_shows_Developer_Mode_and_turns_it_on_for_the_selection()
    {
        var ctx = Context();
        using var vm = new ApplicationsViewModel(ctx, _time) { HideAxisApps = false };
        var on = Samples.Device("10.0.0.1", Samples.App("developermode", "Developer Mode", "1.0.0")) with { Firmware = "13.1.8" };
        var off = Samples.Device("10.0.0.2") with { Firmware = "13.1.8" };
        var old = Samples.Device("10.0.0.3");
        vm.ApplyRows([on, off, old]);

        Assert.Equal("On", vm.Devices.Single(d => d.DeviceId == on.DeviceId).DeveloperModeText);
        Assert.Equal("Off", vm.Devices.Single(d => d.DeviceId == off.DeviceId).DeveloperModeText);
        Assert.Equal("Not available", vm.Devices.Single(d => d.DeviceId == old.DeviceId).DeveloperModeText);
        Assert.True(vm.MayDeveloperMode);

        vm.SetSelectedDevices(vm.Devices.Where(d => d.DeviceId == off.DeviceId));
        vm.TurnOnDeveloperModeCommand.Execute(null);
        var run = Assert.Single(ctx.TaskRuns);
        Assert.Equal((DeveloperMode.TaskPluginId, off.DeviceId), (run.PluginId, Assert.Single(run.DeviceIds)));

        ctx.Denied.Add(PermissionKeys.Task(DeveloperMode.TaskPluginId, DeveloperMode.RunPermission));
        ctx.RaisePermissionsChanged();
        Assert.False(vm.MayDeveloperMode);
    }

    [Fact]
    public async Task Removing_the_Developer_Mode_app_warns_about_unsigned_apps()
    {
        var ctx = Context();
        ctx.ConfirmAnswer = false;
        using var vm = new ApplicationsViewModel(ctx, _time) { HideAxisApps = false };
        var device = Samples.Device("10.0.0.1", Samples.App("developermode", "Developer Mode", "1.0.0")) with { Firmware = "13.1.8" };
        vm.ApplyRows([device]);
        vm.SetSelectedDevices(vm.Devices);
        vm.SetDeviceSelection(vm.SelectedApps);

        await vm.RemoveCommand.ExecuteAsync(null);

        Assert.Contains(DeveloperMode.RemoveWarning, Assert.Single(ctx.Confirmations).Message, StringComparison.Ordinal);
    }
}

/// <summary>The Loan dialog's answer and the clipboard, recorded.</summary>
internal sealed class FakeLoanDialogs : ILoanDialogs
{
    public bool Answer { get; set; }

    public List<LoanDialogViewModel> Shown { get; } = [];

    public List<string> Copied { get; } = [];

    public Task<bool> ShowLoanAsync(LoanDialogViewModel loan)
    {
        Shown.Add(loan);
        return Task.FromResult(Answer);
    }

    public Task CopyAsync(string text)
    {
        Copied.Add(text);
        return Task.CompletedTask;
    }
}
