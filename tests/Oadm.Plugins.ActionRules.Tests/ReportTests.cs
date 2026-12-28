using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

using Oadm.Plugins.ActionRules.Client;
using Oadm.Plugins.ActionRules.Report;
using Oadm.Plugins.ActionRules.Rules;
using Oadm.Plugins.ActionRules.Tools;
using Oadm.Plugins.SnapshotReport.Tests;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.ActionRules.Tests;

/// <summary>The PDF report of the rules: what is in it, the download behind the page and the tool, and the page's button.</summary>
public sealed class ReportTests
{
    private const string Tcp = "com.axis.action.fixed.notification.tcp";
    private const string Ftp = "com.axis.action.fixed.send_images.ftp";
    private const string Light = "com.axis.action.unlimited.irlight";
    private const string TcpKind = "com.axis.recipient.tcp";
    private const string FtpKind = "com.axis.recipient.ftp";
    private const string NightId = "com.axis.schedules.oadm.night";
    private const string Night = "DTSTART:19700101T220000\nDTEND:19700102T060000\nRRULE:FREQ=DAILY";

    private static string? KindOf(DeviceRulesRow row, string template) => template switch
    {
        Tcp => TcpKind,
        Ftp => FtpKind,
        _ => null,
    };

    private static RuleView Rule(string name, string template, (string, string)[] parameters, bool enabled = true, EventFilter? start = null, EventFilter[]? conditions = null, string? timeout = null, string[]? secrets = null) =>
        new(name + template, name, enabled, start, conditions ?? [], timeout, template, [.. parameters.Select(p => new NameValue(p.Item1, p.Item2))], secrets ?? [], "v");

    private static RecipientView Recipient(string name, string kind, (string, string)[] parameters, params string[] secrets) =>
        new(name, name, kind, [.. parameters.Select(p => new NameValue(p.Item1, p.Item2))], secrets, "v");

    /// <summary>Four devices: a TCP rule on all, an FTP rule at night on two, a light on one; a spare rule that is off.</summary>
    private static (List<DeviceRulesRow> Rows, Dictionary<Guid, IDeviceInfo> Devices) Sample()
    {
        var rows = new List<DeviceRulesRow>();
        var devices = new Dictionary<Guid, IDeviceInfo>();
        for (var i = 1; i <= 4; i++)
        {
            var n = i.ToString(CultureInfo.InvariantCulture);
            var device = new FakeDevice { Address = "10.0.0.4" + n, HostName = "Door" + n, Serial = "B8A44F914A0" + n };
            devices[device.Id] = device;
            var rules = new List<RuleView>
            {
                // A password a view would never hold: the report must not write it even then.
                Rule("Notify", Tcp, [("host", "192.168.1.5"), ("port", "33"), ("password", "s3cret-pw")], start: PageTests.VirtualInput, secrets: ["password"]),
                Rule("Spare", Light, [("lightid", "led9")], enabled: false, start: PageTests.VirtualInput),
            };
            if (i <= 2)
            {
                rules.Add(Rule("Night pictures", Ftp, [("host", "ftp.example"), ("password", "")], conditions: [RuleText.ScheduleCondition(NightId)]));
            }

            if (i == 1)
            {
                rules.Add(Rule("Night light", Light, [("lightid", "led0")], start: PageTests.VirtualInput, timeout: "PT10S"));
            }

            rows.Add(new DeviceRulesRow(device.Id, device.Address, "AXIS M3215-LVE", "12.11.77", RowStates.Ok, null, true, rules, null,
                new Dictionary<string, string>(), new Dictionary<string, string> { [NightId] = "Night" }, DateTimeOffset.UnixEpoch)
            {
                Recipients =
                [
                    Recipient("Alarm server", TcpKind, [("host", "192.168.1.5"), ("port", "33"), ("password", "")], "password"),
                    Recipient("Upload", FtpKind, [("host", "ftp.example"), ("password", "")], "password"),
                    Recipient("Unused", TcpKind, [("host", "10.9.9.9"), ("port", "99")]),
                ],
                Schedules =
                [
                    new ScheduleView(NightId, "Night", Night, false, 1, "v"),
                    new ScheduleView("com.axis.schedules.weekends", "Weekends", Night, true, 0, "v"),
                ],
            });
        }

        return (rows, devices);
    }

    private static ReportContent Content()
    {
        var (rows, devices) = Sample();
        return ReportContent.Build(rows, devices, KindOf, CancellationToken.None);
    }

    private static string Text(byte[] pdf)
    {
        var inspector = PdfInspector.Open(pdf);
        var text = new StringBuilder();
        for (var i = 0; i < inspector.PageCount; i++)
        {
            text.Append(inspector.PageText(i)).Append(' ');
        }

        return text.ToString();
    }

    [Fact]
    public void Equal_rules_are_one_rule_with_their_devices_and_off_rules_are_left_out()
    {
        var content = Content();

        Assert.Equal(4, content.Devices);
        Assert.Equal(3, content.RuleCount);
        Assert.Equal(0, content.MoreRules);
        Assert.DoesNotContain(content.Rules, r => r.Name == "Spare");
        var notify = content.Rules[0];
        Assert.Equal(("Notify", 4), (notify.Name, notify.DeviceCount));
        Assert.Equal(["B8A44F914A01", "B8A44F914A02", "B8A44F914A03", "B8A44F914A04"], notify.Devices.Select(d => d.Serial));
        Assert.Equal("Door1", notify.Devices[0].Name);
        Assert.Equal("Send notification through TCP", notify.Action);
        Assert.Equal(["No conditions"], notify.Conditions);
        Assert.Contains(notify.Settings, s => s.Value == "192.168.1.5");
        Assert.Contains(notify.Settings, s => s.Value == "Set");
        Assert.DoesNotContain(notify.Settings, s => s.Value.Contains("s3cret", StringComparison.Ordinal));

        var pictures = content.Rules.Single(r => r.Name == "Night pictures");
        Assert.Equal(["While the conditions hold"], pictures.When);
        Assert.Equal(["Schedule: Night"], pictures.Conditions);
        Assert.Contains(pictures.Settings, s => s.Value == "Empty");
        Assert.Contains("Wait 10 s", content.Rules.Single(r => r.Name == "Night light").When);
    }

    [Fact]
    public void Only_the_recipients_and_schedules_the_rules_use_are_listed()
    {
        var content = Content();

        Assert.Equal(["Alarm server", "Upload"], content.Recipients.Select(r => r.Name));
        Assert.Equal((4, "TCP"), (content.Recipients[0].DeviceCount, content.Recipients[0].Kind));
        var schedule = Assert.Single(content.Schedules);
        Assert.Equal(("Night", 2), (schedule.Name, schedule.DeviceCount));
    }

    [Fact]
    public void The_pdf_has_the_head_the_boxes_the_devices_and_no_password()
    {
        var head = new ReportHead("OADM-SERVER", "joe", new DateTimeOffset(2026, 12, 28, 14, 5, 0, TimeSpan.FromHours(1)));
        var text = Text(ReportPdf.Render(Content(), head, CancellationToken.None));

        Assert.Contains("Action rules", text, StringComparison.Ordinal);
        Assert.Contains("2026-12-28 14:05", text, StringComparison.Ordinal);
        Assert.Contains("4 devices", text, StringComparison.Ordinal);
        Assert.Contains("3 rules", text, StringComparison.Ordinal);
        foreach (var part in new[] { "When", "If", "Then", "Serial number", "B8A44F914A04", "Recipients", "Alarm server", "Schedules", "Page 1 of" })
        {
            Assert.Contains(part, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("s3cret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("led9", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Unused", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Weekends", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_without_rules_says_so_and_the_sample_is_written_for_looking()
    {
        var empty = ReportContent.Build([], new Dictionary<Guid, IDeviceInfo>(), KindOf, CancellationToken.None);
        var head = new ReportHead("OADM-SERVER", "joe", new DateTimeOffset(2026, 12, 28, 14, 5, 0, TimeSpan.Zero));
        var text = Text(ReportPdf.Render(empty, head, CancellationToken.None));
        Assert.Contains("No rules are on.", text, StringComparison.Ordinal);
        Assert.Contains("14:05 UTC", text, StringComparison.Ordinal);

        var sample = ReportPdf.Render(Content(), head, CancellationToken.None);
        if (Environment.GetEnvironmentVariable("OADM_SCREENSHOT_DIR") is { Length: > 0 } outDir)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(Path.Combine(outDir, "action-rules-report.pdf"), sample);
        }
    }

    [Fact]
    public async Task The_download_needs_a_read_is_audited_and_asks_no_device()
    {
        await using var rig = new PageRig();
        var a = rig.Add("10.0.0.1", c => PageTests.AddTcp(c, "Notify", "camera"));
        rig.Add("10.0.0.2", c => PageTests.AddTcp(c, "Notify", "camera"));
        ICorePlugin core = rig.Plugin;
        Assert.Equal(PermissionKeys.Show, core.RequiredPermission(ActionRulesMethods.Report));
        Assert.True(core.IsAudited(ActionRulesMethods.Report));

        var before = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Plugin.OpenDownloadAsync(ActionRulesMethods.Report, null, CancellationToken.None));
        Assert.Equal("Read the devices first.", before.Message);

        await rig.Plugin.InvokeAsync(ActionRulesMethods.Read, null, CancellationToken.None);
        await rig.Plugin.Sweep!.Current;
        var requests = rig.Cameras.Cameras.Values.Sum(c => c.Requests.Count);

        await using var download = await rig.Plugin.OpenDownloadAsync(
            ActionRulesMethods.Report, ActionRulesJson.Serialize(new ReportRequest([a.Id])), CancellationToken.None);
        using var copy = new MemoryStream();
        await download.Content.CopyToAsync(copy);

        Assert.StartsWith("action-rules-", download.FileName, StringComparison.Ordinal);
        Assert.EndsWith(".pdf", download.FileName, StringComparison.Ordinal);
        Assert.Equal("Exported action rules report (1 rule, 1 device)", download.AuditDetail);
        Assert.Equal(copy.Length, download.Length);
        Assert.Contains("1 device", Text(copy.ToArray()), StringComparison.Ordinal);
        Assert.Equal(requests, rig.Cameras.Cameras.Values.Sum(c => c.Requests.Count));
    }

    [Fact]
    public async Task The_tool_answers_the_report_as_a_file_of_the_chosen_devices()
    {
        await using var rig = new PageRig();
        var a = rig.Add("10.0.0.1", c => PageTests.AddTcp(c, "Notify", "camera"));
        rig.Add("10.0.0.2", c => PageTests.AddTcp(c, "Notify", "camera"));
        await rig.Plugin.InvokeAsync(ActionRulesMethods.Read, null, CancellationToken.None);
        await rig.Plugin.Sweep!.Current;
        Assert.True(ActionRuleTools.ReportFile.ReturnsFile);

        var answer = JsonNode.Parse((await rig.Plugin.InvokeAsync(
            ActionRuleTools.ReportFile.Method, $$"""{"device_ids":["{{a.Id}}"],"devices_total":1}""", CancellationToken.None))!)!;

        Assert.Equal(1, answer["rules"]!.GetValue<int>());
        Assert.Equal(1, answer["devices"]!.GetValue<int>());
        var file = answer["file"]!;
        Assert.Equal(ActionRulesMethods.Report, file["method"]!.GetValue<string>());
        Assert.Equal("application/pdf", file["content_type"]!.GetValue<string>());
        var request = ActionRulesJson.Deserialize<ReportRequest>(file["payload_json"]!.GetValue<string>());
        Assert.Equal([a.Id], request.DeviceIds!);
    }

    [Fact]
    public async Task The_button_waits_for_a_read_and_saves_the_report_of_the_read_devices()
    {
        await using var rig = new PageRig();
        rig.Add("10.0.0.1", c => PageTests.AddTcp(c, "Notify", "camera"));
        var vm = rig.ViewModel;
        Assert.False(vm.ReportCommand.CanExecute(null));
        Assert.Equal(ActionRulesViewModel.ReportBlockedText, vm.ReportBlockedReason);

        vm.Activate();
        await Oadm.Sdk.Testing.Eventually.TrueAsync(() => !vm.IsReading && vm.ReportCommand.CanExecute(null), "the read");
        Assert.Null(vm.ReportBlockedReason);

        var gate = new TaskCompletionSource();
        rig.Context.Gates[ActionRulesMethods.Report] = gate;
        var save = vm.ReportCommand.ExecuteAsync(null);
        Assert.True(vm.IsExporting);
        Assert.True(vm.ShowProgress);
        Assert.Equal(ActionRulesViewModel.ExportingText, vm.ProgressRowText);
        Assert.False(vm.ReportCommand.CanExecute(null));
        gate.SetResult();
        await save;

        Assert.False(vm.IsExporting);
        Assert.Null(vm.ErrorText);
        Assert.Matches(@"^action-rules-\d{4}-\d{2}-\d{2}\.pdf$", rig.Dialogs.SavedName);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(rig.Dialogs.Saved!.ToArray(), 0, 4));
    }

    [Fact]
    public async Task A_cancelled_save_dialog_makes_no_report()
    {
        await using var rig = new PageRig();
        rig.Add("10.0.0.1", c => PageTests.AddTcp(c, "Notify", "camera"));
        rig.Dialogs.Save = false;
        var vm = rig.ViewModel;
        vm.Activate();
        await Oadm.Sdk.Testing.Eventually.TrueAsync(() => !vm.IsReading && vm.ReportCommand.CanExecute(null), "the read");

        await vm.ReportCommand.ExecuteAsync(null);

        Assert.DoesNotContain(rig.Context.Calls, c => c.Method == ActionRulesMethods.Report);
        Assert.False(vm.IsExporting);
    }
}
