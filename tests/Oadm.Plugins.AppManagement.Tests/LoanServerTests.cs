using System.Text.Json.Nodes;

using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.AppManagement.Reading;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;

namespace Oadm.Plugins.AppManagement.Tests;

/// <summary>
/// The loan methods of the server part and their tools (docs/spec/development-center.md "Permissions", "MCP"): "Loan devices"
/// guards them, the products are kept 60 s per user, one request per product with the refusal in its row, a password only on
/// demand and never in a list, Return only of one's own loans.
/// </summary>
public sealed class LoanServerTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeCoreContext _ctx = new();
    private readonly FakeUserCalls _users = new();
    private readonly FakeAxisLoans _loans;
    private readonly FakeCallContext _anna;
    private AppManagementPlugin _plugin = null!;

    public LoanServerTests()
    {
        _ctx.UserCalls = _users;
        _ctx.Audit = new FakePluginAudit();
        _ctx.AutoAdd = new FakeDeviceAutoAdd(_ctx);
        _loans = new FakeAxisLoans(_ctx, _time);
        _loans.Products.Add(Product(12, "M3138-LVE", "12.6.97", ["12.6.97", "13.1.8", "11.11.150"]));
        _loans.Products.Add(Product(13, "Q1656-LE", "13.1.8", ["13.1.8"], available: false));
        _anna = _ctx.CallAsAllDevices("anna");
        _anna.AxisLoans = _loans;
        _users.Set("anna", _anna);
    }

    public async Task InitializeAsync()
    {
        _plugin = new AppManagementPlugin(new AppManagementOptions { Time = _time, EventInterval = TimeSpan.FromHours(1), StartLoanWatch = false });
        await _plugin.StartAsync(_ctx, CancellationToken.None);
    }

    public async Task DisposeAsync() => await _plugin.DisposeAsync();

    internal static AxisLoanProduct Product(int id, string model, string axisOs, IReadOnlyList<string> versions, bool available = true) =>
        new(id, model, "Box camera", null, axisOs, versions, "ARTPEC-8", "aarch64", "3840x2160", true, true, 2024, available, available ? null : Now + TimeSpan.FromHours(15));

    private async Task<T> CallAsync<T>(ICallContext call, string method, object? payload) =>
        AppManagementJson.Deserialize<T>(await _ctx.InvokeAsync(_plugin, call, method, payload is null ? null : AppManagementJson.Serialize(payload)));

    private async Task<JsonNode> ToolAsync(ICallContext call, string method, string payload) =>
        JsonNode.Parse((await _ctx.InvokeAsync(_plugin, call, method, payload))!)!;

    [Fact]
    public void Loan_devices_is_a_permission_of_its_own_and_guards_every_loan_method_and_tool()
    {
        ICorePlugin core = _plugin;
        var loan = Assert.Single(core.Permissions, p => p.Key == LoanInfo.LoanPermission);
        Assert.Equal("Loan devices", loan.Name);
        foreach (var method in new[] { AppManagementMethods.LoanProducts, AppManagementMethods.Loans, AppManagementMethods.LoanCreate, AppManagementMethods.LoanReturn, AppManagementMethods.LoanPassword })
        {
            Assert.Equal(LoanInfo.LoanPermission, core.RequiredPermission(method));
        }

        foreach (var tool in core.Tools.Where(t => t.Area is "loan" or "loans"))
        {
            Assert.Equal(LoanInfo.LoanPermission, core.RequiredPermission(tool.Method));
        }

        Assert.Equal(AppManagementInfo.ViewPermission, core.RequiredPermission(AppManagementMethods.GetRows));
        Assert.Equal([DeveloperMode.TaskPluginId], core.TaskPlugins.Select(t => t.Id));
        Assert.Equal(["products", "list", "create", "return"], core.Tools.Where(t => t.Area is "loan" or "loans").Select(t => t.Name));
        Assert.True(core.Tools.Single(t => t.Name == "return").Destructive);
    }

    [Fact]
    public async Task Without_a_sign_in_the_tabs_ask_for_one()
    {
        _loans.HasSession = false;

        var reply = await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest());

        Assert.True(reply.NeedsSignIn);
        Assert.Equal(AxisServiceTexts.SignIn, reply.Message);
        Assert.Empty(_loans.Calls);
    }

    [Fact]
    public async Task An_older_host_says_it_cannot_loan()
    {
        var call = _ctx.CallAsAllDevices("bert");

        var reply = await CallAsync<LoanProductsReply>(call, AppManagementMethods.LoanProducts, new LoanProductsRequest());

        Assert.Equal(AxisServiceTexts.NotSupported, reply.Message);
    }

    [Fact]
    public async Task The_products_are_kept_a_minute_per_user_and_Refresh_reads_again()
    {
        var first = await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest());
        await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest());
        Assert.Equal(2, first.Products.Count);
        Assert.Single(_loans.Calls, c => c == "products");

        await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest { Refresh = true });
        Assert.Equal(2, _loans.Calls.Count(c => c == "products"));

        _time.Advance(LoanInfo.ProductCache);
        await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest());
        Assert.Equal(3, _loans.Calls.Count(c => c == "products"));
    }

    [Fact]
    public async Task Loan_makes_one_request_per_product_and_keeps_a_refusal_in_its_row()
    {
        await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest());
        _loans.Refusals[13] = "The device is not available.";

        var reply = await CallAsync<LoanCreateReply>(_anna, AppManagementMethods.LoanCreate, new LoanCreateRequest
        {
            Items = [new LoanItem { ProductId = 12, AxisOs = "13.1.8" }, new LoanItem { ProductId = 13, AxisOs = "13.1.8" }],
            Duration = LoanDuration.Days,
            Count = 3,
            Reason = LoanReason.AxisOsTest,
        });

        Assert.NotNull(reply.Results.Single(r => r.ProductId == 12).LoanId);
        Assert.Equal("The device is not available.", reply.Results.Single(r => r.ProductId == 13).Error);
        var request = Assert.Single(_loans.Requests, r => r.ProductId == 12);
        Assert.Equal(("13.1.8", 3, AxisLoanUnit.Days, "AXIS OS Test"), (request.AxisOs, request.Count, request.Unit, request.Reason));
        Assert.Empty(_ctx.DeviceList); // never inside the page call
        await _plugin.Watch!.TickAsync(CancellationToken.None);
        Assert.Single(_ctx.DeviceList); // ready at once: the watch's next look added it
    }

    [Fact]
    public async Task A_loan_with_the_switch_off_keeps_Developer_Mode_off()
    {
        await CallAsync<LoanProductsReply>(_anna, AppManagementMethods.LoanProducts, new LoanProductsRequest());

        var reply = await CallAsync<LoanCreateReply>(_anna, AppManagementMethods.LoanCreate, new LoanCreateRequest
        {
            Items = [new LoanItem { ProductId = 12, AxisOs = "13.1.8" }],
            Reason = LoanReason.AcapTest,
            DeveloperMode = false,
        });
        await _plugin.Watch!.TickAsync(CancellationToken.None);

        var loanId = Assert.Single(reply.Results).LoanId!.Value;
        Assert.Equal(DeveloperModeState.Off, _plugin.Watch.Find("anna", loanId)!.DeveloperMode);
        Assert.Empty(_ctx.TaskRuns);
    }

    [Theory]
    [InlineData(LoanDuration.Hours, 0)]
    [InlineData(LoanDuration.Hours, 721)]
    [InlineData(LoanDuration.Days, 31)]
    public async Task A_wrong_count_is_refused_before_Axis_is_asked(LoanDuration duration, int count)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CallAsync<LoanCreateReply>(_anna, AppManagementMethods.LoanCreate, new LoanCreateRequest
        {
            Items = [new LoanItem { ProductId = 12, AxisOs = "13.1.8" }],
            Duration = duration,
            Count = count,
        }));
        Assert.DoesNotContain(_loans.Calls, c => c.StartsWith("create", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Other_needs_a_text_and_a_start_in_the_past_is_refused()
    {
        Assert.Equal(LoanTexts.EnterReason, LoanChecks.ReasonError(LoanReason.Other, " "));
        Assert.Null(LoanChecks.ReasonError(LoanReason.Other, "Demo"));
        Assert.Equal(LoanTexts.StartInPast, LoanChecks.StartError(Now - TimeSpan.FromHours(1), Now));
        Assert.Equal(LoanTexts.StartTooLate, LoanChecks.StartError(Now + TimeSpan.FromDays(91), Now));
        await Assert.ThrowsAsync<ArgumentException>(() => CallAsync<LoanCreateReply>(_anna, AppManagementMethods.LoanCreate, new LoanCreateRequest
        {
            Items = [new LoanItem { ProductId = 12, AxisOs = "13.1.8" }],
            Reason = LoanReason.Other,
        }));
    }

    [Fact]
    public async Task The_list_never_holds_a_password_and_the_password_is_read_on_demand()
    {
        var loan = _loans.Add(_loans.Loan(1060, "M3138-LVE", "12.6.97", AxisLoanStatus.Active, Now, Now + TimeSpan.FromHours(2)));
        var password = await _loans.PasswordAsync(loan.Id, CancellationToken.None);

        var json = await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.Loans, "{}");
        Assert.DoesNotContain(password, json!, StringComparison.Ordinal);
        var row = Assert.Single(AppManagementJson.Deserialize<LoansReply>(json).Loans);
        Assert.Equal("195.60.68.14:41060", row.Address);
        Assert.Equal(LoanTexts.Model("M3138-LVE"), LoanTexts.Model(row.Model));

        var reply = await CallAsync<LoanPasswordReply>(_anna, AppManagementMethods.LoanPassword, new LoanIdRequest { LoanId = 1060 });
        Assert.Equal(password, reply.Password);
    }

    [Fact]
    public async Task My_loans_asks_Axis_once_and_Refresh_at_most_once_a_minute()
    {
        _loans.Add(_loans.Loan(1062, "M3138-LVE", "12.6.97", AxisLoanStatus.Active, Now, Now + TimeSpan.FromHours(2)));
        int Reads() => _loans.Calls.Count(c => c == "loans");
        string Refresh() => AppManagementJson.Serialize(new LoansRequest { Refresh = true });

        await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.Loans, "{}");
        await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.Loans, "{}");
        Assert.Equal(1, Reads()); // the second read is the server's copy

        await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.Loans, Refresh());
        Assert.Equal(1, Reads()); // the last call to Axis was less than a minute ago

        _time.Advance(LoanInfo.RefreshLimit);
        var json = await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.Loans, Refresh());
        Assert.Equal(2, Reads());
        Assert.Single(AppManagementJson.Deserialize<LoansReply>(json).Loans);
    }

    [Fact]
    public async Task Return_ends_ones_own_loan_and_removes_its_camera()
    {
        _loans.Add(_loans.Loan(1061, "M3138-LVE", "12.6.97", AxisLoanStatus.Active, Now, Now + TimeSpan.FromHours(2)));
        await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.Loans, "{}");
        await _plugin.Watch!.TickAsync(CancellationToken.None);
        Assert.Single(_ctx.DeviceList);

        await _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.LoanReturn, AppManagementJson.Serialize(new LoanIdRequest { LoanId = 1061 }));

        Assert.Equal(AxisLoanStatus.Cancelled, _loans.Loans[1061].Status);
        Assert.Empty(_ctx.DeviceList);
    }

    [Fact]
    public async Task Another_users_loan_cannot_be_returned()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => _ctx.InvokeAsync(_plugin, _anna, AppManagementMethods.LoanReturn, AppManagementJson.Serialize(new LoanIdRequest { LoanId = 9999 })));
    }

    [Fact]
    public async Task The_tools_list_products_and_loans_without_passwords()
    {
        var products = await ToolAsync(_anna, "tool.products", """{"only_available":true}""");
        Assert.Equal(1, products["total"]!.GetValue<int>());
        Assert.Equal(12, products["products"]![0]!["id"]!.GetValue<int>());

        _loans.Add(_loans.Loan(1062, "M3138-LVE", "13.1.8", AxisLoanStatus.Scheduled, Now + TimeSpan.FromHours(1), Now + TimeSpan.FromHours(3)));
        var password = await _loans.PasswordAsync(1062, CancellationToken.None);
        var loans = await ToolAsync(_anna, "tool.list", "{}");
        Assert.DoesNotContain(password, loans.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1062, loans["loans"]![0]!["loan_id"]!.GetValue<int>());
    }

    [Fact]
    public async Task Create_is_previewed_without_a_loan_and_run_makes_it()
    {
        var preview = await ToolAsync(_anna, "tool.create.preview", """{"product_ids":[12],"unit":"hours","count":4,"reason":"acap_test"}""");
        Assert.Single(preview["loans"]!.AsArray());
        Assert.Equal("13.1.8", preview["loans"]![0]!["axis_os"]!.GetValue<string>()); // the newest version
        Assert.DoesNotContain(_loans.Calls, c => c.StartsWith("create", StringComparison.Ordinal));

        var run = await ToolAsync(_anna, "tool.create", """{"product_ids":[12],"unit":"hours","count":4,"reason":"acap_test"}""");
        Assert.NotNull(run["loans"]![0]!["loan_id"]);
        Assert.Single(_loans.Requests);
    }

    [Fact]
    public async Task Return_is_previewed_without_a_change_and_run_returns()
    {
        _loans.Add(_loans.Loan(1063, "M3138-LVE", "12.6.97", AxisLoanStatus.Active, Now, Now + TimeSpan.FromHours(2)));

        var preview = await ToolAsync(_anna, "tool.return.preview", """{"loan_id":1063}""");
        Assert.Equal(1063, preview["loan_id"]!.GetValue<int>());
        Assert.Equal(AxisLoanStatus.Active, _loans.Loans[1063].Status);
        Assert.DoesNotContain(_loans.Calls, c => c.StartsWith("return", StringComparison.Ordinal));

        await ToolAsync(_anna, "tool.return", """{"loan_id":1063}""");
        Assert.Equal(AxisLoanStatus.Cancelled, _loans.Loans[1063].Status);
    }
}
